using System;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// =====================================================================================
    /// THE SCHEDULER. One Update, one cursor, no coroutines.
    /// =====================================================================================
    ///
    /// This replaces v1's <c>StealthOvermind</c> AND <c>CoroutineManager</c>, both deleted. The
    /// deletion is the point: every SoM coroutine had the same latent shape - a <c>while (true)</c>
    /// whose body could <c>continue</c> past its only <c>yield</c> - and cross-cutting rule 7
    /// exists because one of them (the ally loop) reached it. A rule that has to be remembered at
    /// every future edit is a rule that will eventually be forgotten; a design with no coroutines
    /// in it cannot break the rule at all. Do not add one.
    ///
    /// -------------------------------------------------------------------------------------
    /// THE PER-FRAME ORDER. FIXED. SIBLINGS DEPEND ON IT.
    /// -------------------------------------------------------------------------------------
    ///   1. <see cref="CreatureRegistry"/>.Tick(now)      - discovery, validation, track pruning.
    ///   2. <see cref="PlayerRegistry"/>.Tick(now)        - roster on its cadence, poses every frame.
    ///   3. <see cref="VegetationSampler"/>.Tick(now)     - ONE player per call, by design. Not a loop.
    ///   4. per player, in roster order:
    ///          <see cref="VisibilitySystem"/>.Update(p, now)
    ///          <see cref="NoiseSystem"/>.Update(p)
    ///          <see cref="HidingSystem"/>.Evaluate(p, now)
    ///          <see cref="CamoSystem"/>.Evaluate(p, now)
    ///          p.MarkSensed(now)                          - LAST. It stamps all four as fresh
    ///                                                       together and must not run until every
    ///                                                       one of them has been written.
    ///   4b. <see cref="Budget.OpenEvaluationWindow"/> - closes the non-discretionary prelude.
    ///   5. the creature cursor, per creature visited:
    ///          resolve directives -> tier -> due? -> per track: <see cref="StealthBrain"/>.Evaluate
    ///          (which runs <see cref="Perception"/> itself) -> the act layer -> the digest.
    ///   6. <see cref="AllyCall"/>.Tick(now) - drains the ally-call ring that BehaviorSystem filled
    ///          from the MonsterAI.UpdateAI postfix.
    ///
    /// Steps 1-4 AND 6 run whenever <see cref="Runtime.Active"/>. Step 5 additionally requires
    /// <see cref="Runtime.Perceiving"/>, because a degraded SoM holds no opinion about creatures
    /// while still owing the HUD an honest read of the local player's own sensing factors. Step 6
    /// is outside that gate on purpose - see the call site.
    ///
    /// -------------------------------------------------------------------------------------
    /// TIERING IS BY DISTANCE TO THE NEAREST TRACKED PLAYER. NEVER Player.m_localPlayer.
    /// -------------------------------------------------------------------------------------
    /// v1 opened its loop with <c>Player p = Player.m_localPlayer</c> and slept for a whole second
    /// when it was null (StealthOvermind.cs:39-44). On a dedicated server that field is null
    /// forever, so the entire mod evaluated nothing at all there - and on a client it meant a
    /// creature chasing a remote player across the map was tiered by how far it was from YOU.
    /// <see cref="PlayerRegistry.TryGetNearest"/> is the only measure that is correct on every
    /// peer, headless ones included. <c>Player.m_localPlayer</c> does not appear in this file and
    /// must not be added to it.
    ///
    /// -------------------------------------------------------------------------------------
    /// WHEN THE BUDGET RUNS OUT, SoM DOES NOT HAND PERCEPTION BACK TO VANILLA
    /// -------------------------------------------------------------------------------------
    /// The full argument is on <see cref="Budget"/> and is not repeated here, but the one-line
    /// version, because somebody will read <see cref="ExpireStaleAnswers"/> and try to turn it into
    /// a fall through: vanilla's sense methods run at 20 Hz per target-holding creature and end in an
    /// unconditional <c>Physics.Raycast</c> (facts §2.8), so "let vanilla handle it" costs MORE
    /// than the capped work SoM just declined to do, and perceives more as well. Budget exhaustion
    /// therefore keeps SoM's last measurement and lets it decay toward false. Falling through is
    /// correct on a CAPABILITY failure - <see cref="Runtime.Degraded"/> - and on nothing else.
    ///
    /// -------------------------------------------------------------------------------------
    /// ALLOCATION
    /// -------------------------------------------------------------------------------------
    /// Zero in the steady state. The cursor is an int, the decision object is created once, and
    /// every loop indexes rather than enumerates - a <c>foreach</c> over <c>IEnumerable</c> boxes
    /// its enumerator, and this walks the whole registry every tenth of a second. The try/catch
    /// blocks are hand written rather than routed through <see cref="Runtime.Guard"/> for the same
    /// reason <c>CreatureRegistry</c> writes its own: <c>Guard</c> takes an <c>Action</c> and every
    /// call site here needs the frame clock, so each one would capture a closure - a heap
    /// allocation per frame, forever, in the file whose stated budget is zero.
    ///
    /// THREADING. Main thread only.
    /// </summary>
    public static class Scheduler
    {
        // =============================================================================
        // SEAMS TO THE ACT AND REPLICATION LAYERS
        // =============================================================================
        //
        // WHY DELEGATES RATHER THAN DIRECT CALLS INTO Act/BehaviorSystem AND Net/TrackDigest.
        // The plan builds WP-7 (patches + act) and WP-8 (replication) in PARALLEL with this work
        // package, not before it. A direct static call would make the scheduler uncompilable until
        // both landed, and would invert the stated dependency direction. It would also make the
        // scheduler untestable on its own: with both sinks null this file is a complete, correct
        // sensing driver that simply performs no actions, which is exactly what "SoM inert is
        // byte-for-byte vanilla" wants.
        //
        // The handlers are assigned ONCE at install time (method group conversion allocates one
        // delegate, then never again). Do not assign a lambda that captures, and do not reassign
        // per frame.

        /// <summary>
        /// Called once per (creature, player) pair immediately after the brain has produced a
        /// decision. <paramref name="decided"/> carries <see cref="StealthBrain.Evaluate"/>'s return
        /// value: false means SoM holds no opinion about this pair and
        /// <paramref name="decision"/> is in its pristine, vanilla-floor state.
        ///
        /// <paramref name="decision"/> IS THE SCHEDULER'S SHARED INSTANCE. It is reset and rewritten
        /// for the very next pair, so a handler must consume it synchronously and must never retain
        /// the reference (cross-cutting rule 10).
        ///
        /// A HANDLER MUST NOT ADD OR REMOVE TRACKS on this creature. The loop that calls it holds a
        /// slot index, and <see cref="TrackTable"/> renumbers its slots on any removal - the same
        /// rule, and the same reason, as the cursor not being a handle to a creature.
        /// </summary>
        public delegate void ActHandler(CreatureState cs, ref Track trk, PlayerProfile player,
                                        in Directives dir, StealthDecision decision, bool decided,
                                        float now);

        /// <summary>
        /// Called once per creature after every one of its tracks has been evaluated - the point at
        /// which the creature's aggregate state is final for this pass and the replicated digest
        /// can be gated on it.
        /// </summary>
        public delegate void PublishHandler(CreatureState cs, in Directives dir, float now);

        /// <summary>The act layer's entry point, or null while it is not installed.</summary>
        public static ActHandler Act;

        /// <summary>The replication layer's entry point, or null while it is not installed.</summary>
        public static PublishHandler Publish;

        // =============================================================================
        // STATE
        // =============================================================================

        // ONE decision object for the whole mod. StealthBrain resets it at the top of every
        // evaluation, so it carries nothing between pairs; v1 allocated one per call, including on
        // the cache-hit path that threw it straight away (brain survey §4.1).
        private static readonly StealthDecision _decision = new StealthDecision();

        // The cursor is an INDEX, not a handle. CreatureRegistry removes by shifting the tail down,
        // so relative order is stable but a removal below the cursor renumbers everything after it -
        // which can make the cursor skip exactly one entry per removal. That is harmless (the entry
        // is visited next lap) and it is why the registry publishes StructuralVersion.
        private static int _cursor;
        private static int _cursorVersion = int.MinValue;

        // Whether a full registry maintenance tick has run since the world came up. Runtime.Active
        // waits for it so that no patch body can observe a half-built registry.
        private static bool _primed;

        // Whether the previous tick found a live world, so teardown runs exactly once on the way
        // down rather than every frame of the main menu.
        private static bool _wasUp;

        private static float _lastPerfLogTime = float.NegativeInfinity;

        /// <summary>Seconds between <c>LogPerformance</c> dumps. Long, because the interesting
        /// signal is the trend and the acceptance criterion has its own dedicated warning.</summary>
        public const float PerfLogInterval = 10f;

        /// <summary>Ticks executed since the last teardown. Diagnostic.</summary>
        public static long TicksRun { get; private set; }

        /// <summary>Where the cursor currently sits, for the debug overlay.</summary>
        public static int CursorPosition => _cursor;

        // =============================================================================
        // ENTRY POINT
        // =============================================================================

        /// <summary>Convenience overload for the plugin's single <c>Update</c>.</summary>
        public static void Tick() => Tick(Time.deltaTime);

        /// <summary>
        /// THE one entry point. Called from the plugin's single <c>MonoBehaviour.Update</c> and
        /// from nowhere else; do not create a second MonoBehaviour to drive part of this.
        ///
        /// <paramref name="dt"/> is the FRAME delta and is used only to size the frame's work
        /// quota. It is never handed to an evaluation - see <see cref="EvaluateTracks"/> for why
        /// that distinction is the difference between a tiered scheduler that integrates correctly
        /// and one that silently scales every rate by 1/N.
        /// </summary>
        public static void Tick(float dt)
        {
            // The mod's clock is Time.time throughout - CreatureState.LastEvalTime,
            // Track.LastEvalTime, Directives.ResolvedAt and every cadence in the model are stamped
            // with it. One clock, read once per frame, threaded into everything below. (The
            // BUDGET's clock is deliberately different: it is wall time, because what it bounds is
            // how long the frame takes. See Budget.ElapsedMs.)
            float now = Time.time;

            // "World up" is deliberately not "a local player exists". ZNet and ZNetScene are both
            // present on a dedicated server, which owns creatures and must run the whole model;
            // Player.m_localPlayer is not, and testing it is the defect that made v1 inert there.
            bool worldUp = ZNet.instance != null && ZNetScene.instance != null;
            bool wanted = worldUp && SOMConfig.StealthOverrideEnabled;

            if (!wanted)
            {
                if (_wasUp) Shutdown();
                return;
            }

            _wasUp = true;

            // ---------------------------------------------------------------------
            // THE SINGLE OWNER OF Runtime.Active
            // ---------------------------------------------------------------------
            // SOMConfig deliberately does not write this flag, and neither does the patch
            // installer. Two writers on one boolean, evaluated at different points in the frame,
            // fight: one sets it from the config change handler, the other clears it from its own
            // idea of world state, and the game oscillates between modded and vanilla perception
            // for as long as both are running. The acceptance criterion "with SoM inert the game is
            // byte-for-byte vanilla" is only testable when exactly one component decides.
            //
            // On the first tick of a world _primed is false, so SoM is inert for one frame while
            // the registry builds itself. That frame costs nothing: an unregistered creature has no
            // record, a patch that finds no record has no opinion, and vanilla runs. Self-healing
            // by construction rather than by a special case.
            Runtime.Active = _primed;

            TicksRun++;
            Budget.BeginFrame(dt);

            try
            {
                CreatureRegistry.Tick(now);
                _primed = true;
            }
            catch (Exception ex) { ReportOnce("Scheduler.CreatureRegistry", ex); }

            try { PlayerRegistry.Tick(now); }
            catch (Exception ex) { ReportOnce("Scheduler.PlayerRegistry", ex); }

            // ONE player per call, by design (VegetationSampler owns its own round robin and its
            // own staleness gate). Looping it here would turn a single OverlapSphere per frame into
            // one per player per frame and defeat the entire point of the sampler.
            try { VegetationSampler.Tick(now); }
            catch (Exception ex) { ReportOnce("Scheduler.VegetationSampler", ex); }

            try { SensePlayers(now); }
            catch (Exception ex) { ReportOnce("Scheduler.SensePlayers", ex); }

            // Everything above this line is non-discretionary and is measured but not charged - see
            // Budget.OpenEvaluationWindow. Everything below it is the deferrable work the budget
            // actually governs.
            Budget.OpenEvaluationWindow();

            // Degraded means a capability SoM depends on did not bind. It holds no opinion about
            // creatures at all then - the brain would refuse every evaluation anyway - so the
            // cursor is skipped entirely rather than run to produce nothing. This is the ONLY
            // condition under which SoM stops driving creatures and lets vanilla have them; budget
            // exhaustion is not one, see ExpireStaleAnswers.
            if (Runtime.Perceiving)
            {
                try { RunCursor(now, dt); }
                catch (Exception ex) { ReportOnce("Scheduler.RunCursor", ex); }
            }

            // ---------------------------------------------------------------------
            // PHASE 6 - DRAIN THE ALLY-CALL RING
            // ---------------------------------------------------------------------
            // AllyCall.Request is enqueued from BehaviorSystem, which runs from the
            // MonsterAI.UpdateAI postfix rather than from this loop, so the ring is filled on
            // vanilla's AI clock and drained on ours. Nothing else drains it: through 1.9.9 this
            // call was missing entirely, the ring filled to Capacity and every subsequent request
            // was refused, so no ally call in the mod ever performed.
            //
            // DELIBERATELY OUTSIDE THE Runtime.Perceiving BLOCK ABOVE. AllyCall.Tick's own header
            // requires this: "the ring must keep draining while SoM is inert so that re-enabling
            // mid-session does not perform a queue of stale calls from before the switch." Each
            // popped request is refused individually inside Perform, which checks Perceiving
            // itself - so draining while inert discards work rather than doing it.
            //
            // AFTER the cursor, so a call requested by this frame's AI ticks is served on the next
            // frame rather than racing the evaluation that justified it. Self-bounded by
            // MaxDrainsPerTick, so it needs no budget gate of its own.
            try { AllyCall.Tick(now); }
            catch (Exception ex) { ReportOnce("Scheduler.AllyCall", ex); }

            // ---------------------------------------------------------------------
            // PHASE 7 - TELEMETRY
            // ---------------------------------------------------------------------
            // Outside the Runtime.Perceiving gate, like AllyCall and for a similar reason: sneak
            // time is a fact about the local player's pose, not an opinion about a creature, so it
            // keeps accruing while SoM is degraded - and the export side must keep writing its
            // file regardless, because a file that quietly stops being written while staying on
            // disk is the exact stale-data failure the BarrkBOT contract documents.
            //
            // Metrics collection first, export second, so that on the host (who is both a reporter
            // and the aggregator) a publish is at worst one sweep away from being consumed rather
            // than two.
            try { StealthMetrics.Tick(now, dt); }
            catch (Exception ex) { ReportOnce("Scheduler.StealthMetrics", ex); }

            try { MetricsExport.Tick(now); }
            catch (Exception ex) { ReportOnce("Scheduler.MetricsExport", ex); }

            MaybeLogPerformance(now);
        }

        // =============================================================================
        // PHASE 4 - THE PER-PLAYER SENSING PASS
        // =============================================================================

        /// <summary>
        /// Recomputes the four intrinsic sensing factors for every player, once per frame, in the
        /// order the sensing package requires.
        ///
        /// ONCE PER PLAYER, NEVER ONCE PER (CREATURE, PLAYER). None of these four functions takes
        /// an observer, so v1 recomputing them inside the per-creature evaluation was N times the
        /// work for one distinct answer - the single largest waste in the old cost model (brain
        /// survey §7, "adding P players naively multiplies evaluations by P... unless §5 is fixed
        /// first"). This loop is that fix, and it is why <see cref="PlayerProfile"/> exists.
        /// </summary>
        private static void SensePlayers(float now)
        {
            int count = PlayerRegistry.Count;

            for (int i = 0; i < count; i++)
            {
                PlayerProfile p = PlayerRegistry.At(i);
                if (p == null) continue;

                VisibilitySystem.Update(p, now);
                NoiseSystem.Update(p);
                HidingSystem.Evaluate(p, now);
                CamoSystem.Evaluate(p, now);

                // LAST, and only once all four have been written: MarkSensed stamps them as a set,
                // and PlayerProfile.SensesValid is what tells Perception the factors are a
                // measurement rather than the floor.
                p.MarkSensed(now);

                // THE ONLY CALLER OF EmitSenseDebug, AND IT DID NOT EXIST UNTIL 2.0.1.
                //
                // PlayerProfile.EmitSenseDebug's own header says it exists so the four sensing
                // lines are printed once per player per tick. It had no call site anywhere in the
                // mod. VisibilitySystem and NoiseSystem each logged themselves, so [Visibility]
                // and [Noise] appeared and looked complete - while [Hiding] and [Camo], which have
                // no logging of their own, had never been printed by any build of SoM.
                //
                // That is not a cosmetic gap. The HUD's eye is sized by EffectiveVisibility, which
                // is Visibility x (1 - Hiding) x (1 - Camo), so with two of the three terms
                // invisible a tester report about the eye could not be checked against anything.
                // Every one of its four calls early-outs on the debug flag before formatting.
                //
                // AFTER MarkSensed on purpose: the four lines describe a set that is now stamped
                // fresh, and a reader comparing a log line against SensesValid should never see
                // one printed from a half-written profile.
                p.EmitSenseDebug();
            }
        }

        // =============================================================================
        // PHASE 5 - THE CREATURE CURSOR
        // =============================================================================

        /// <summary>
        /// Walks its quota of the registry. The quota is sized so that one full lap takes
        /// <see cref="Budget.TargetLapPeriod"/>, which is the near tier's cadence - a creature
        /// cannot be evaluated ten times a second if the cursor only reaches it five.
        /// </summary>
        private static void RunCursor(float now, float dt)
        {
            int count = CreatureRegistry.Count;
            if (count <= 0)
            {
                _cursor = 0;
                return;
            }

            // The registry renumbered itself since the last frame. The cursor is not a handle to a
            // creature, so nothing is lost by keeping it where it is - it is only re-anchored when
            // it has fallen off the end.
            int version = CreatureRegistry.StructuralVersion;
            if (version != _cursorVersion)
            {
                _cursorVersion = version;
                if (_cursor > count) _cursor = 0;
            }

            int quota = Budget.VisitQuota(count, dt);

            for (int visited = 0; visited < quota; visited++)
            {
                // Re-read every iteration. Nothing in a visit registers or drops a creature today,
                // but a future act layer that despawns one must not be able to make At() throw.
                count = CreatureRegistry.Count;
                if (count <= 0) break;

                if (_cursor >= count)
                {
                    _cursor = 0;
                    Budget.NoteLapComplete(count, PlayerRegistry.Count, now);
                }

                CreatureState cs = CreatureRegistry.At(_cursor);

                // ADVANCE BEFORE ANY EARLY-OUT. Every path out of Visit is a return, and a cursor
                // advanced at the bottom of such a loop is the same bug class as a coroutine that
                // can `continue` past its only yield: it would wedge the sweep on the first
                // ineligible creature, forever. The registry's own sweeps advance here for the same
                // reason and say so in the same words.
                _cursor++;

                if (cs == null) continue;

                // Per creature rather than per loop. A creature whose components were destroyed
                // between the registry's validation sweep and this visit throws inside Unity's own
                // property getters, and one such creature must not take the whole frame's schedule
                // down with it.
                try { Visit(cs, now); }
                catch (Exception ex) { ReportOnce("Scheduler.Visit", ex); }
            }
        }

        /// <summary>
        /// One creature. Split into a cheap half that always runs and an expensive half that the
        /// cadence and the budget gate.
        ///
        /// THE CHEAP HALF ALWAYS RUNS, AND THAT IS WHAT MAKES THE TIER TABLE HONEST. Tiering by a
        /// distance sampled at the tier's own cadence is circular: a creature that drifted into the
        /// dormant tier would then only re-measure its distance every half second, so a player
        /// sprinting at it would be noticed late by exactly the tier that was supposed to be too far
        /// away to matter. Distance and tier are refreshed on every lap; the cadence gates only the
        /// evaluation.
        /// </summary>
        private static void Visit(CreatureState cs, float now)
        {
            // Self-gating at CreatureState.ExemptRecheckInterval, so calling it every lap is free
            // and neither this nor the registry's validation sweep has to know about the other -
            // whichever gets there first pays.
            cs.RefreshExemption(now);

            // Self-gating on CreatureState.DamageHooked, so this is one field test per creature per
            // lap. It is here as well as in the BaseAI.Awake postfix because the Awake patch only
            // ever sees creatures that spawn AFTER the patch layer installed - every creature
            // already in the world when SoM came up, and every creature the discovery sweep finds
            // because the patch failed to install, reaches the registry without passing through it.
            // The subscription must not depend on which route the creature took to get here.
            DamageHook.Subscribe(cs);

            // Retired, not owned by this peer, exempt, no track table, dead, or an invalid view.
            // One property rather than a checklist: v1 spread the equivalent tests across seven
            // patches and two of them were missing the exemption test entirely.
            if (!cs.Drivable)
            {
                cs.Tier = Budget.TierDormant;
                return;
            }

            Vector3 pos = cs.Tf.position;

            if (PlayerRegistry.TryGetNearest(pos, out PlayerProfile nearest, out float sqrDist))
            {
                cs.NearestPlayerDistSq = sqrDist;
                cs.NearestPlayerId = nearest.PlayerId;
            }
            else
            {
                // Nobody perceivable anywhere. Positive infinity loses every "is it inside" test,
                // which parks the creature in the dormant tier - the right answer when there is
                // nobody to be near.
                cs.NearestPlayerDistSq = float.PositiveInfinity;
                cs.NearestPlayerId = 0L;
            }

            Directives dir = ResolveDirectives(cs, now);

            // Rule 0 of the directive precedence order: an exempt creature runs vanilla AI and no
            // other field on the snapshot means anything. The cached CreatureState.IsExempt catches
            // up within a second through RefreshExemption above; this is the same answer a second
            // earlier, read from the snapshot that was just resolved.
            if (dir.Exempt)
            {
                cs.Tier = Budget.TierDormant;
                return;
            }

            StealthConfigModel cfg = SOMConfig.Active;

            // The creature's OWN sense radius, not a global constant: SoM_SenseRangeMul and the
            // named profiles both scale it, and a tier table that did not follow would put a
            // creature with four times the range in the dormant tier while it was still hunting.
            float radius = Mathf.Max(dir.VisualRange(cfg.MaxVisualRange), dir.HearingRange(cfg.MaxHearingRange));

            int tier = Budget.TierFor(cs.NearestPlayerDistSq, radius);
            cs.Tier = tier;

            TrackTable tracks = cs.Tracks;

            // A creature with no tracks has nothing to decay and nobody to sense, so it visits on
            // the slow idle cadence. Its TIER is still current - the cheap half above ran - so a
            // player walking into range is picked up on the next lap, not on the next idle visit.
            bool hasTracks = tracks != null && !tracks.IsEmpty;
            float cadence = hasTracks ? Budget.CadenceFor(tier) : Budget.IdleCadence;

            if (now < cs.NextEvalTime)
            {
                ExpireStaleAnswers(cs, now);
                return;
            }

            // -----------------------------------------------------------------------------
            // THE BUDGET GATE. Read the comment on Budget before changing this.
            // -----------------------------------------------------------------------------
            // Declining here does NOT push NextEvalTime out, so the creature stays due and is
            // taken by the first lap that has room. The cursor keeps moving either way, so the
            // creatures that get the budget rotate rather than the same ones winning every frame,
            // and MayEvaluate's per-tier limits mean the far ones are cut off first.
            if (!Budget.MayEvaluate(tier))
            {
                Budget.NoteStarvedVisit();
                ExpireStaleAnswers(cs, now);
                return;
            }

            EvaluateTracks(cs, tracks, in dir, radius, now);

            cs.LastEvalTime = now;
            cs.NextEvalTime = now + cadence;
            Budget.NoteEvaluation();
        }

        /// <summary>
        /// The decay-toward-false half of the budget policy, run on every visit that does not
        /// evaluate - whether because the creature is not due yet or because the budget is spent.
        ///
        /// It expires POSITIVE sensing bits that SoM has not re-measured inside
        /// <see cref="Budget.AnswerExpirySeconds"/>, and nothing else. In particular:
        ///
        ///   - It does not touch <see cref="Track.Detection"/>. <see cref="Perception"/> owns the
        ///     decay expression and a second copy of it here is how the two quietly stop matching.
        ///     Detection decays on the next real evaluation, integrated over the true elapsed time.
        ///   - It does not stamp <see cref="Track.LastEvalTime"/>. That stamp means "SoM measured
        ///     this pair", it is <see cref="TrackTable"/>'s eviction key, and writing it here would
        ///     both lie and protect a track nobody is modelling from being reclaimed.
        ///   - It only ever clears. Clearing is strictly less perception (rule 8), so this path
        ///     cannot make a creature notice anything it would not otherwise have noticed.
        ///
        /// WHY IT WRITES THE TRACK AT ALL, when <see cref="Budget.PositiveIsTrustworthy"/> already
        /// lets a reader apply the horizon itself: because the track is read by consumers that are
        /// not the sense patches - the HUD, the legacy <see cref="AwarenessSystem"/> projection,
        /// the replicated digest - and a latched "can see" that only the patch layer knows to
        /// disbelieve is three components disagreeing about one creature. Both halves exist and
        /// they agree by construction.
        /// </summary>
        private static void ExpireStaleAnswers(CreatureState cs, float now)
        {
            TrackTable tracks = cs.Tracks;
            if (tracks == null) return;

            int slots = tracks.Count;

            for (int s = 0; s < slots; s++)
            {
                ref Track trk = ref tracks.At(s);

                // Overwhelmingly the common case, and one branch on three bools is cheaper than the
                // subtraction that follows it.
                if (!trk.CanSee && !trk.CanHear && !trk.HadLos) continue;

                if (Budget.PositiveIsTrustworthy(in trk, now)) continue;

                trk.CanSee = false;
                trk.CanHear = false;
                trk.HadLos = false;

                Budget.NoteExpiredAnswer();
            }
        }

        /// <summary>
        /// Admits any newly in-range player to the creature's track table, then evaluates every
        /// track it holds.
        ///
        /// THE dt HANDED TO AN EVALUATION IS PER PAIR AND IS WALL-CLOCK SINCE THAT PAIR WAS LAST
        /// EVALUATED - never <c>Time.deltaTime</c>. A tiered scheduler visits a creature every N
        /// frames, so the frame delta would scale every rate in the model by 1/N: detection would
        /// accrue at a tenth of its configured speed for a background creature and <c>TimeSinceSeen</c>
        /// would run ten times slow, which reads as "the mob remembers you forever". v1 got this
        /// right (StealthOvermind.cs:115-117) and it is the one thing about v1's driver that this
        /// one copies unchanged, including the clamp - which now lives on
        /// <see cref="StealthBrain.MaxEvalTimestep"/> so that every caller of the brain gets the
        /// same bounded integration whatever it thinks it is measuring.
        /// </summary>
        /// <summary>True when any track of this creature sits at Alerted or above - the only rungs at which
        /// GroupEvaluator can call for help, and so the only time the ally census is worth taking.</summary>
        private static bool AnyTrackAlerted(TrackTable tracks)
        {
            int n = tracks.Count;
            for (int s = 0; s < n; s++)
            {
                ref Track t = ref tracks.At(s);
                if (t.PlayerId != 0L && t.State >= VanillaAlertness.Alerted) return true;
            }
            return false;
        }

        private static void EvaluateTracks(CreatureState cs, TrackTable tracks, in Directives dir,
                                           float radius, float now)
        {
            if (tracks == null) return;

            // ---- Admission. The ONLY place a track is created.
            //
            // Bounded by distance rather than by roster size, so a ten-player server does not give
            // every creature ten tracks: a creature only remembers people who have been close
            // enough to be perceivable. That is also what keeps the acceptance case's pair count
            // far below creatures x players.
            float admit = Budget.SanitiseRadius(radius) * Budget.TrackAdmitFraction;
            float admitSqr = admit * admit;

            Vector3 pos = cs.Tf.position;
            int players = PlayerRegistry.Count;

            for (int i = 0; i < players; i++)
            {
                PlayerProfile p = PlayerRegistry.At(i);
                if (p == null) continue;

                // Zero is never a player identity - Player.GetPlayerID() returns it for an invalid
                // ZNetView - and TrackTable.GetOrAdd THROWS on it rather than minting a track every
                // half-spawned player would silently share. Filtered here, which is where the
                // filtering belongs.
                if (p.PlayerId == 0L) continue;

                // Dead, or no known pose. Nothing to perceive, and admitting them would evict
                // somebody who can be.
                if (!p.IsPerceivable) continue;

                float dx = p.Position.x - pos.x;
                float dy = p.Position.y - pos.y;
                float dz = p.Position.z - pos.z;
                if (dx * dx + dy * dy + dz * dz > admitSqr) continue;

                // May evict the stalest track when the table is full; the returned ref is
                // deliberately discarded, because the evaluation loop below reaches every slot
                // anyway and doing the work here would evaluate the newcomer twice.
                tracks.GetOrAdd(p.PlayerId, now);
            }

            // ---- The ally census, read once per creature rather than once per track. The count
            // belongs to the creature, not to the pair: a creature standing near four players must
            // not get four times the group behaviour. Zero and "nobody has counted" are the same
            // safe value by design, so a census that has never run simply suppresses ally calls.
            // TAKING the census (2.1.0). Until 2.0.10 nothing ever called SetCensus, so this block always
            // read zero and no creature ever called for help. It is taken only for a creature that could
            // call - one already Alerted or Engaged with some player, as of its last evaluation - and at
            // most once per CensusMaxAge (3 s, the ally-call cooldown), so a quiet world pays nothing and
            // a fight pays one roster lap per creature every few seconds. A creature that turns Alerted on
            // this pass is counted on its next one; the call cooldown is longer than that.
            // 2.1.1: the census counts the creature's own family only, and is not taken at all while
            // the server has calls for help switched off.
            if (AllyCall.Enabled && !cs.Group.CensusIsCurrent(now) && AnyTrackAlerted(tracks))
            {
                try { cs.Group.SetCensus(AllyCall.CountAllies(cs), now); }
                catch (Exception ex) { Runtime.ReportFault("Scheduler.AllyCensus", ex); }
            }

            int allies = 0;
            bool inGroup = false;
            if (cs.Group.CensusIsCurrent(now))
            {
                allies = cs.Group.NearbyAllyCount;
                inGroup = allies > 0;
            }

            // ---- Evaluation. Slot order, and the table is NOT mutated inside this loop - the
            // admission pass above is finished, so no eviction can renumber a slot under it.
            ActHandler act = Act;
            int slots = tracks.Count;

            for (int s = 0; s < slots; s++)
            {
                ref Track trk = ref tracks.At(s);

                long playerId = trk.PlayerId;
                if (playerId == 0L) continue;

                // The player left the roster (logged out, or their body unloaded). The track is
                // left exactly as it is: CreatureRegistry's validation sweep prunes it at
                // TrackPruneAge, and ExpireStaleAnswers drops any positive it still holds, so
                // nothing latches and nothing is thrown away that a returning player would want back.
                if (!PlayerRegistry.TryGet(playerId, out PlayerProfile p) || p == null) continue;

                float pairDt = trk.LastEvalTime > 0f ? now - trk.LastEvalTime : 0f;
                if (float.IsNaN(pairDt) || pairDt < 0f) pairDt = 0f;
                else if (pairDt > StealthBrain.MaxEvalTimestep) pairDt = StealthBrain.MaxEvalTimestep;

                // Captured BEFORE the brain runs: the pair's previous sense state is what turns
                // this evaluation's result into events (a rising CanSee edge, a crossed alertness
                // rung) for the telemetry counters. Three copies of already-loaded fields - free.
                bool wasSee = trk.CanSee;
                bool wasHear = trk.CanHear;
                VanillaAlertness wasState = trk.State;

                // StealthBrain runs Perception itself (sensing, the LOS cast, the mist gate and the
                // detection integration) and then the five evaluators, writing the answer into the
                // shared decision. False means "no opinion about this pair", and the decision is
                // then pristine - which is a complete, vanilla-floor answer, not an error.
                bool decided = StealthBrain.Evaluate(cs, ref trk, in p, in dir, pairDt, now,
                                                     allies, inGroup, _decision);

                if (act != null) act(cs, ref trk, p, in dir, _decision, decided, now);

                // AFTER the act layer: BehaviorSystem may escalate the track further this same
                // pass (a damage-synchronised state, an ally call), and an edge the act layer
                // produced is as real an event as one the brain produced.
                StealthMetrics.NoteEdges(playerId, wasSee, wasHear, wasState, ref trk);
            }

            // ---- One digest per creature, after every track is final. The digest is gated on real
            // change by WP-8; calling it per track would ask it to make that decision N times for
            // one creature and would bump the ZDO revision for a creature that has not moved.
            PublishHandler publish = Publish;
            if (publish != null) publish(cs, in dir, now);
        }

        // =============================================================================
        // DIRECTIVES
        // =============================================================================

        /// <summary>
        /// The creature's resolved directive snapshot for this visit.
        ///
        /// Re-read from the ZDO on <see cref="CreatureState.DirectiveRecheckInterval"/> and
        /// reconstructed from the record's cached primitives in between. Directives change at spawn
        /// time and essentially never after, one second of staleness is invisible, and the
        /// alternative - five ZDO lookups per creature per visit at ten visits a second - is real
        /// money for an answer that does not move. Deliberately NOT cached against
        /// <c>ZDO.DataRevision</c> (rule 5): the revision churns on every position change of any
        /// owned moving creature, so a revision-keyed cache misses for exactly the creatures that
        /// matter.
        ///
        /// The reconstruction reproduces the resolver's OUTPUT, not its inputs -
        /// <see cref="CreatureState"/> stores the resolved primitives precisely so it needs no
        /// compile-time dependency on the interop layer. The one field it cannot recover is
        /// <see cref="Directives.Source"/>, which is diagnostic only and is reported as
        /// <see cref="DirectiveSource.Zdo"/>: the VALUES are byte-identical either way, because a
        /// resolution that found no ZDO stores exactly the defaults a reconstruction produces.
        /// </summary>
        private static Directives ResolveDirectives(CreatureState cs, float now)
        {
            if (cs.DirectivesStale(now))
            {
                Directives fresh = Directives.Resolve(cs.Ai, now);

                if (fresh.Exempt)
                {
                    // An exempt creature has no directives at all - rule 1 stops the resolver
                    // before it reads another key - so the record is cleared rather than filled
                    // with stale values that would come back if the exemption were lifted.
                    // CreatureState.IsExempt is NOT written here: RefreshExemption owns that field,
                    // and one resolved value with two writers is how a single resolver quietly
                    // becomes two implementations.
                    cs.ClearDirectives(now);
                }
                else
                {
                    cs.ApplyDirectives(fresh.ForceAlert, fresh.IgnoreLoS, fresh.SenseRangeMul,
                                       fresh.Profile != null ? fresh.Profile.Name : "", now);
                }

                return fresh;
            }

            // Default rather than default(Directives): the latter has SenseRangeMul == 0 and a null
            // Profile, which the range helpers would have to defend against on every read.
            Directives d = Directives.Default;

            d.Exempt = cs.IsExempt;
            d.ForceAlert = cs.DirForceAlert;
            d.IgnoreLoS = cs.DirIgnoreLoS;
            d.SenseRangeMul = cs.DirSenseRangeMul;

            // The empty name is short-circuited rather than passed to Get(), which is what the
            // resolver itself does - Get() on an unknown name warns, and the empty name is not a
            // name, it is the absence of one.
            d.Profile = string.IsNullOrEmpty(cs.DirProfile) ? ProfileTable.Default : ProfileTable.Get(cs.DirProfile);

            d.Source = DirectiveSource.Zdo;
            d.Resolved = true;
            d.ResolvedAt = cs.DirectivesCheckedTime;

            return d;
        }

        // =============================================================================
        // TEARDOWN
        // =============================================================================

        /// <summary>
        /// Drops every piece of world-scoped state. Runs on world unload, when the user turns the
        /// override off, and from the plugin's <c>OnDestroy</c>. Idempotent.
        ///
        /// ORDER MATTERS IN ONE PLACE: <see cref="CreatureRegistry.Clear"/> returns every track
        /// table to the pool, so <see cref="Pools.Reset"/> must follow it or the pool drops its
        /// free list and then has the tables handed back into an empty one.
        /// </summary>
        public static void Shutdown()
        {
            // First, always, and before anything is torn down: a patch body that fires mid-teardown
            // must find SoM inert rather than half-cleared.
            Runtime.Active = false;

            _wasUp = false;
            _primed = false;
            _cursor = 0;
            _cursorVersion = int.MinValue;
            _lastPerfLogTime = float.NegativeInfinity;
            TicksRun = 0;

            try { CreatureRegistry.Clear(); }
            catch (Exception ex) { ReportOnce("Scheduler.Shutdown.CreatureRegistry", ex); }

            try { PlayerRegistry.Clear(); }
            catch (Exception ex) { ReportOnce("Scheduler.Shutdown.PlayerRegistry", ex); }

            try { VegetationSampler.Clear(); }
            catch (Exception ex) { ReportOnce("Scheduler.Shutdown.VegetationSampler", ex); }

            // The v1-compatible projection. It holds no Unity references, but a few hundred rows
            // describing creatures from the previous world are worth dropping at the boundary.
            try { AwarenessSystem.ClearAll(); }
            catch (Exception ex) { ReportOnce("Scheduler.Shutdown.AwarenessSystem", ex); }

            try { Pools.Reset(); }
            catch (Exception ex) { ReportOnce("Scheduler.Shutdown.Pools", ex); }

            // Telemetry last among the clears: MetricsExport.Clear flushes a final file write, and
            // that write must not be able to race a registry that is mid-teardown above it.
            try { StealthMetrics.Clear(); }
            catch (Exception ex) { ReportOnce("Scheduler.Shutdown.StealthMetrics", ex); }

            try { MetricsExport.Clear(); }
            catch (Exception ex) { ReportOnce("Scheduler.Shutdown.MetricsExport", ex); }

            Budget.Reset();

            // A new world deserves fresh diagnostics: a failure suppressed in the last session must
            // not hide the same failure in this one, and the throttle is documented as teardown-only
            // for exactly this call.
            Runtime.ResetErrorSuppression();
        }

        // =============================================================================
        // DIAGNOSTICS
        // =============================================================================

        private static void MaybeLogPerformance(float now)
        {
            // Null-checked rather than assumed: the entries are bound in SOMConfig.Init, and the
            // scheduler can legitimately run a frame before a config file has been touched.
            if (SOMConfig.LogPerformance == null || !SOMConfig.LogPerformance.Value) return;
            if (now - _lastPerfLogTime < PerfLogInterval) return;

            _lastPerfLogTime = now;

            ShadowsOfMidgard.Log?.LogInfo(
                $"{Budget.DebugSummary()} creatures={CreatureRegistry.Count} players={PlayerRegistry.Count} " +
                $"cursor={_cursor} ticks={TicksRun}");
        }

        // One error line per site, then silence. A scheduler fault repeats every frame for every
        // creature; unthrottled that is tens of thousands of lines a minute and it buries the stack
        // trace that would let somebody fix it. Same policy, and the same reasoning, as
        // Runtime.Report - reimplemented here only because Runtime's set is private to it.
        private static readonly System.Collections.Generic.HashSet<string> _reported =
            new System.Collections.Generic.HashSet<string>();

        private static void ReportOnce(string site, Exception ex)
        {
            if (_reported.Add(site))
                ShadowsOfMidgard.Log?.LogError($"[SoM] Exception in {site} (further occurrences suppressed): {ex}");
        }

        /// <summary>Clears the error suppression set. Teardown only - <see cref="Shutdown"/> does
        /// not call it, because <see cref="Runtime.ResetErrorSuppression"/> is the one the reload
        /// path is documented against and clearing both from one place would hide a fault that
        /// survived the reload.</summary>
        public static void ResetErrorSuppression() => _reported.Clear();

        /// <summary>A one-line summary for the debug overlay and for bug reports. Allocates.</summary>
        public static string DebugSummary()
        {
            return $"[SoM][Scheduler] active={Runtime.Active} perceiving={Runtime.Perceiving} " +
                   $"primed={_primed} cursor={_cursor}/{CreatureRegistry.Count} " +
                   $"players={PlayerRegistry.Count} act={(Act != null)} publish={(Publish != null)}";
        }
    }
}
