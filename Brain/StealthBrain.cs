using System;
using System.Collections.Generic;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// The per-evaluation scalars that are neither intrinsic to the player (those live on
    /// <see cref="PlayerProfile"/>), nor persistent memory of the pair (that lives on
    /// <see cref="Track"/>), nor persistent facts about the creature (those live on
    /// <see cref="CreatureState"/>). Built once by <see cref="StealthBrain.Evaluate"/> and handed to
    /// every evaluator as <c>in</c>.
    ///
    /// WHY IT EXISTS AT ALL. v1 stashed exactly these values on <c>AwarenessData</c> -
    /// <c>SelfHealthPercent</c>, <c>PlayerHealthPercent</c>, <c>TargetDistance</c>,
    /// <c>NearbyAlliesCount</c>, <c>IsPartOfGroup</c> - and the survey found three of the five were
    /// dead on arrival while the other two were written by a *different* coroutine on a *different*
    /// cadence, so the group logic read a census up to 2.5 seconds old (brain survey §4.5). None of
    /// them is memory: every one is resampled from scratch on every evaluation and nothing reads
    /// them between evaluations. Storing a per-evaluation input on a persistent record is what makes
    /// "who wrote this and when" unanswerable, so v2 passes them instead of storing them.
    ///
    /// TWO OF THE FIVE ARE PER-PAIR AND THREE ARE PER-CREATURE, AND THAT IS WHY THIS IS ONE STRUCT
    /// RATHER THAN A FIELD ON EACH RECORD. <see cref="TargetHealth"/> and <see cref="Distance"/>
    /// describe the creature's relationship to ONE player - putting them on the creature would
    /// recreate v1's single-player defect one level down - while <see cref="SelfHealth"/>,
    /// <see cref="NearbyAllies"/> and <see cref="InGroup"/> are the same for every player the
    /// creature is tracking. The evaluators want all five together, once, in the units they were
    /// sampled in.
    ///
    /// NO METHODS, NO PROPERTIES, ON PURPOSE. It is passed as <c>in</c> on a path that runs at up to
    /// 20 Hz per (creature, player) pair, and the compiler emits a DEFENSIVE COPY of an <c>in</c>
    /// struct on every non-readonly member invocation. <see cref="Directives"/> has exactly that
    /// problem and both <see cref="Perception"/> and this file work around it by copying once,
    /// deliberately and visibly. A struct with nothing but fields never triggers it.
    /// </summary>
    public struct BrainInput
    {
        /// <summary>
        /// The live config snapshot, resolved once at the top of the evaluation and threaded
        /// through, exactly as v1 threaded <c>cfg</c> into all five evaluators. Never null -
        /// <c>SOMConfig.Active</c> is a <c>static readonly</c> instance whose fields the binder
        /// mutates in place - so evaluators do not null-check it.
        /// </summary>
        public StealthConfigModel Cfg;

        /// <summary>
        /// Seconds since THIS PAIR was last evaluated, already sanitised and clamped to
        /// <see cref="StealthBrain.MaxEvalTimestep"/>. Not the frame delta: the scheduler tiers by
        /// distance, so the two differ by an order of magnitude for a distant creature.
        /// </summary>
        public float Dt;

        /// <summary><c>Time.time</c> for this evaluation. Passed rather than re-read so every phase
        /// agrees on "now" and so a test harness can drive the brain on a synthetic clock.</summary>
        public float Now;

        /// <summary>The creature's own health as a 0..1 fraction. 1 (unhurt) when unreadable -
        /// see <see cref="StealthBrain.HealthFraction"/> for why that is the safe direction.</summary>
        public float SelfHealth;

        /// <summary>The tracked player's health as a 0..1 fraction, or 1 when unreadable (which
        /// includes every player whose character object is not instantiated on this peer).</summary>
        public float TargetHealth;

        /// <summary>
        /// Root-to-root distance from the creature to the tracked player, in metres, or
        /// <c>float.MaxValue</c> when the player has no known pose. Root positions, because that is
        /// what vanilla measures (<c>Vector3.Distance(target.transform.position, me.position)</c>,
        /// L4597) - NOT the line-of-sight aim point, which is a different rule for a different job.
        /// </summary>
        public float Distance;

        /// <summary>
        /// How many allied creatures are within <see cref="StealthBrain.NearbyAllyRadius"/>, or 0
        /// when nobody has taken a census. Zero is the vanilla floor: no census means no group
        /// behaviour, never an assumed group.
        /// </summary>
        public int NearbyAllies;

        /// <summary>Whether the census considers this creature part of a group. False when no
        /// census was taken, for the same reason as <see cref="NearbyAllies"/>.</summary>
        public bool InGroup;
    }

    /// <summary>
    /// =====================================================================================
    /// THE DECISION PIPELINE. One creature, ONE PLAYER, one evaluation.
    /// =====================================================================================
    ///
    /// WHAT CHANGED, AND WHY IT IS THE POINT OF THE OVERHAUL. v1's entry point was
    /// <c>Evaluate(MonsterAI ai, Player p, float dt)</c> and every single caller passed
    /// <c>Player.m_localPlayer</c> (brain survey §3, sites 1-3). One creature therefore had one
    /// detection level, one alertness rung and one last-known position, all describing one human
    /// being, and the three sense patches answered that same value for whatever <c>Character</c>
    /// vanilla happened to be asking about. In multiplayer that means a creature saw everybody or
    /// nobody depending on how well the local player was hidden, and vanilla's <c>FindEnemy</c> -
    /// which calls <c>CanSenseTarget</c> once per candidate and then picks the geometrically nearest
    /// one that passed - resolved purely on distance, including onto a fully sneaking second player.
    /// v2 evaluates PER TRACK: one pass per (creature, player) pair, writing into that pair's
    /// <see cref="Track"/>.
    ///
    /// -------------------------------------------------------------------------------------
    /// THE SCHEDULER IS THE SINGLE OWNER OF EVALUATION CADENCE.
    /// -------------------------------------------------------------------------------------
    /// v1's frame-level decision cache is GONE - <c>_evalCache</c>, <c>StableAIKey</c>,
    /// <c>MigrateCacheCoroutine</c>, <c>CleanupStaleCache</c>, <c>TryGetCachedDecision</c> and
    /// <c>MAX_DECISION_AGE_FRAMES</c> are not reimplemented anywhere in v2, deliberately. Nothing in
    /// this file decides whether an evaluation is due; the scheduler (WP-6a) decides, and this file
    /// does what it is told, every time it is told. A second caching layer keyed on a network id is
    /// redundant machinery whose only possible contribution is to DISAGREE with the layer that
    /// actually owns the question - and v1's disagreed in three separate ways at once: the key
    /// degenerated to <c>GetInstanceID()</c> because <c>ZDOID.UserID</c> is the spawning peer's id
    /// and is identical for every object that peer spawned; the cleanup ran only from inside
    /// <c>Evaluate</c>, so it stopped the moment evaluation stopped and the dictionary froze at its
    /// high-water mark forever; and a creature whose ZDO was momentarily unresolved started a fresh
    /// unbounded coroutine on EVERY evaluation to rename a key to itself. The key also encoded
    /// <c>ZDOID.UserKey</c>, which cross-cutting rule 4 forbids outright.
    ///
    /// NO COROUTINES ANYWHERE. Cross-cutting rule 7 exists because v1's coroutines could
    /// <c>continue</c> past their only <c>yield</c>; v2 designs the bug class out by not having the
    /// construct. This file is straight-line code called from the scheduler's single <c>Update</c>.
    ///
    /// -------------------------------------------------------------------------------------
    /// THE BRAIN DECIDES. IT DOES NOT ACT.
    /// -------------------------------------------------------------------------------------
    /// v1's <c>DetermineAction</c> called <c>BehaviorSystem.CallNearbyAllies</c> from inside the
    /// evaluation (<c>StealthBrain.cs:259</c>), which meant a helper that mutates OTHER creatures'
    /// awareness records ran halfway through this creature's decision, before its own result had
    /// even been written - and it did so through an allocating <c>Physics.OverlapSphere</c> at 30 m
    /// that also built a <c>List&lt;string&gt;</c> of collider names with debug switched off.
    /// v2 emits the intent on <see cref="StealthDecision.GroupBehavior"/> and returns. The act layer
    /// (WP-7) reads the intent, owns the physics, owns the debounce and owns the side effects. One
    /// direction of travel: sensing -> decision -> action, never a loop back into the middle of a
    /// decision.
    ///
    /// -------------------------------------------------------------------------------------
    /// ZERO ALLOCATION PER EVALUATION.
    /// -------------------------------------------------------------------------------------
    /// The <see cref="StealthDecision"/> is passed IN and <c>Reset()</c>, never <c>new</c>ed - see
    /// the ownership contract at the top of Decision.cs. <see cref="BrainInput"/> is a struct. The
    /// only string this file can produce is the debug trace, and it is built inside a debug gate.
    /// v1 allocated a decision on every call INCLUDING on the cache-hit path that threw it straight
    /// away, and built a six-hole interpolated trace unconditionally, in release, with debug off -
    /// roughly 600-700 bytes per evaluation of pure waste (brain survey §4.1 rows 1-2).
    ///
    /// THREADING. Main thread only: Unity transforms, physics and <c>Time.frameCount</c>.
    /// </summary>
    public static class StealthBrain
    {
        // =============================================================================
        // CONSTANTS - v1's, kept at v1's values, moved here so there is one copy
        // =============================================================================

        /// <summary>
        /// Radius of an ally call, in metres. v1 <c>StealthBrain.NEARBY_ALLY_RADIUS</c>.
        ///
        /// PUBLIC because the census that fills <see cref="BrainInput.NearbyAllies"/> and the act
        /// layer that performs the call must both use the SAME number as the evaluator that decided
        /// to make it. v1 had 30 f written into <c>StealthBrain</c>, <c>CoroutineManager</c> and
        /// <c>BehaviorSystem</c> independently; three copies of a radius is three chances for the
        /// creature that decided it was in a group to call to a different set of creatures than the
        /// one it was counting.
        /// </summary>
        public const float NearbyAllyRadius = 30f;

        /// <summary>
        /// Minimum seconds between two ally calls from one Engaged creature. v1
        /// <c>StealthBrain.ALLY_CALL_COOLDOWN</c>.
        ///
        /// THE COUNTDOWN ITSELF NOW BELONGS TO THE ACT LAYER, and this constant is published so that
        /// layer can honour v1's cadence. v1 ran the countdown on <c>AwarenessData</c> because the
        /// brain also performed the call; with the two separated, a debounce owned by the decider
        /// and a debounce owned by the actor would be two clocks for one behaviour. The actor owns
        /// it, exactly as it owns the <c>Alert()</c> debounce (WP-7).
        /// </summary>
        public const float AllyCallCooldown = 3f;

        /// <summary>
        /// Multiplier applied to <see cref="AllyCallCooldown"/> for the ALERTED branch - v1's
        /// <c>ALLY_CALL_COOLDOWN * 1.5f</c>. The two branches are distinguishable on the emitted
        /// intent by <c>GroupBehavior.MinAlliesForGroupAction</c>: 2 is the Engaged branch, 1 is the
        /// Alerted one, exactly as v1 set them.
        /// </summary>
        public const float AlertedAllyCallCooldownMul = 1.5f;

        /// <summary>
        /// Ceiling on the integration timestep, in seconds. v1's
        /// <c>StealthOvermind.MAX_EVAL_TIMESTEP</c>, moved here.
        ///
        /// WHY IT MOVED. v1 clamped in the driver, so the clamp was a property of one particular
        /// driver: the second caller of <c>Evaluate</c> (the attack prefix, brain survey §3 site 16)
        /// passed a raw <c>Time.deltaTime</c> into the same record the Overmind was integrating with
        /// a multi-frame delta. Clamping at the entry point instead means every caller gets the same
        /// bounded integration regardless of what it thinks it is measuring, and there is no path
        /// where a load hitch or a resumed-from-pause frame slams detection from 0 to 1 in one step.
        /// The scheduler should use the same constant when it computes its own dt, so the two agree.
        ///
        /// The clamp is behaviour-identical to v1 for the parity harness: v1 applied exactly this
        /// value immediately before the call, so the evaluators saw the clamped number either way.
        /// </summary>
        public const float MaxEvalTimestep = 0.5f;

        // =============================================================================
        // ENTRY POINT
        // =============================================================================

        /// <summary>
        /// Evaluates one (creature, player) pair with no ally census - i.e. with group behaviour at
        /// the floor. This is the correct overload for every caller that has not run a census: zero
        /// allies and "not in a group" is what v1 itself reported for any creature its ally coroutine
        /// had not reached yet, and it can only ever suppress an ally call, never invent one.
        /// </summary>
        public static bool Evaluate(CreatureState cs, ref Track trk, in PlayerProfile p, in Directives dir,
                                    float dt, float now, StealthDecision decision)
            => Evaluate(cs, ref trk, in p, in dir, dt, now, 0, false, decision);

        /// <summary>
        /// Evaluates one (creature, player) pair and fills <paramref name="decision"/>. Returns true
        /// when the decision is meaningful; false means SoM holds no opinion about this pair right
        /// now and <paramref name="decision"/> has been left in its pristine, all-default state.
        ///
        /// FALSE IS A COMPLETE ANSWER, NOT AN ERROR. A reset decision reads as: nothing sensed,
        /// Unaware, no detection, no pursuit, no attack, no flee, no search - the vanilla floor
        /// (cross-cutting rule 8). A caller that ignores the return value and applies the decision
        /// anyway therefore applies nothing, which is the correct failure.
        ///
        /// <paramref name="trk"/> MUST be the track for <paramref name="p"/>. It is checked rather
        /// than assumed: writing one player's decision into another player's track is silent,
        /// undiagnosable, and precisely the class of defect this rewrite exists to remove.
        /// Carry the <c>long</c> <see cref="Track.PlayerId"/> across frames, never a slot index -
        /// any mutation of the table renumbers the slots.
        ///
        /// <paramref name="dt"/> is seconds since THIS PAIR was last evaluated, not since the last
        /// frame.
        /// </summary>
        public static bool Evaluate(CreatureState cs, ref Track trk, in PlayerProfile p, in Directives dir,
                                    float dt, float now, int nearbyAllies, bool inGroup, StealthDecision decision)
        {
            // Nothing to write into. Not an exception: the scheduler owns the instance and a null
            // here means the scheduler is broken, which is its own bug report, not this one's.
            if (decision == null) return false;

            // RULE 1 OF THE OWNERSHIP CONTRACT (Decision.cs): reset before ANY evaluator touches the
            // instance, once per (creature, player) PAIR - not once per creature per frame. One
            // creature's single decision object is written and read several times in one pass, and
            // player B must not inherit player A's SearchTarget, flee confidence or debug block.
            // It is also what makes every early return below a complete, vanilla-floor answer.
            decision.Reset();

            // Runtime.Guard/GuardBool cannot be used here and the try/catch is not an oversight.
            // Both take a delegate, and a lambda cannot capture a `ref` parameter (CS1628); even if
            // it could, a closure per call is a heap allocation on a path that runs at up to 20 Hz
            // per (creature, player) pair, which is the exact budget this rewrite exists to protect.
            // Perception and the compat layer reached the same conclusion for the same reason and
            // report through their own throttled reporter, as this does. The catch is not optional:
            // this is reached from the scheduler's Update and, indirectly, from patch bodies, and an
            // exception escaping into vanilla's FindEnemy is unrecoverable and not rate-limited.
            try
            {
                // -------------------------------------------------------------------------
                // GATES. Cheapest and most decisive first.
                // -------------------------------------------------------------------------

                // Inactive or degraded: SoM holds no opinion about anything. The acceptance
                // criterion for the whole mod is that this flag makes the game byte-for-byte
                // vanilla, which is only testable if every entry point tests exactly this one flag.
                if (!Runtime.Perceiving) return false;

                // The single question CreatureState exists to answer: not retired, owned by this
                // peer, not exempt, tracks rented, components alive, ZNetView valid. v1 spread the
                // equivalent checks across seven patches and two of them were missing the exemption
                // test entirely, so exempt creatures had their awareness mutated on damage.
                if (cs == null || !cs.Drivable) return false;

                // Belt and braces against the cached exemption flag in CreatureState being up to a
                // second stale: the resolved directive snapshot is re-read on its own cadence and
                // also reports Exempt when SoM is not perceiving at all. Field read on an `in`
                // parameter - no defensive copy.
                if (dir.Exempt) return false;

                if (p == null) return false;

                // cs.Drivable implies cs.Alive, so neither of these is null and neither needs the
                // Unity == dance a second time.
                Character self = cs.Creature;
                BaseAI ai = cs.Ai;

                // v1's guard, kept. For a creature Character this is vanilla's base implementation
                // and answers false (a dead monster is destroyed rather than flagged), so it costs a
                // virtual call and covers the modded and Player-typed cases where it does not.
                if (self.IsDead()) return false;

                // SLEEPING. v1 bailed here too, and vanilla's own FindEnemy skips sleeping creatures
                // as targets. Accumulating detection for a creature vanilla considers asleep, and
                // then applying it the instant it wakes, is more perception than vanilla grants.
                //
                // The three patch-visible sensing bits are cleared on the way out, because those are
                // read by the sense prefixes and a stale "true" on a sleeping creature is the one
                // thing this early return could get wrong. Detection and State are deliberately left
                // alone rather than being decayed by hand - a second copy of Perception's decay
                // expression here is how the two quietly stop matching - and LastEvalTime is
                // deliberately NOT stamped, so the track ages normally and TrackTable.PruneStale
                // reclaims it. A sleeping creature forgetting everything is the desired end state:
                // vanilla's own Sleep() clears m_targetCreature and calls SetAlerted(false), and a
                // creature can only fall asleep while every player is beyond m_fallAsleepDistance,
                // i.e. far outside any sensing range, so the tracks are already at the floor.
                if (ai.IsSleeping())
                {
                    trk.CanSee = false;
                    trk.CanHear = false;
                    trk.HadLos = false;
                    return false;
                }

                // Zero is not a player identity (Player.GetPlayerID() returns 0 for an invalid
                // ZNetView) and TrackTable refuses to create a track for it, so a zero here means
                // the caller handed us a slot it should have filtered.
                if (trk.PlayerId == 0L || trk.PlayerId != p.PlayerId) return false;

                // A negative or NaN dt runs detection backwards or poisons it permanently - every
                // comparison against NaN is false, so a NaN detection level never trips a threshold
                // again and never decays out. The ceiling is MaxEvalTimestep; see the constant.
                if (float.IsNaN(dt) || dt < 0f) dt = 0f;
                else if (dt > MaxEvalTimestep) dt = MaxEvalTimestep;

                // =========================================================================
                // PHASE 1 - SENSING AND DETECTION INTEGRATION
                // =========================================================================
                // Perception owns all of it: the four intrinsic factors come off the player profile,
                // and distance falloff, the FOV cone, the line-of-sight cast, the MIST GATE and the
                // detection integral are computed here, once, against this pair. It is NOT
                // reimplemented in this file, and it must not be: there is exactly one place in the
                // mod where a "clear line of sight" is decided (Perception.SampleCore) and that is
                // what makes "the mist gate is never skipped" checkable by reading twenty lines
                // instead of auditing every call site.
                //
                // IT RUNS EVEN WHEN THE PLAYER CANNOT BE MEASURED - dead, unloaded, ghosted, or with
                // no computed sensing factors yet. Perception's no-measurement path DECAYS detection
                // and AGES TimeSinceSeen rather than leaving the track alone, and the phases below
                // must see that decay: skipping the rest of the pipeline for an unmeasurable player
                // would freeze the state ladder and the give-up timer, and a creature that remembers
                // you forever is more perception, not less.
                PerceptionResult per = Perception.Evaluate(cs, in p, in dir, ref trk, dt, now);

                // The decision mirrors what the track now says. v1 assigned these inside the sensing
                // evaluator and then, at phase 10, copied them BACK onto the record; v2's authority
                // is the track, written once by Perception, and the decision is a read of it.
                decision.CanSee = trk.CanSee;
                decision.CanHear = trk.CanHear;
                decision.CanSense = trk.CanSense;
                decision.SensingConfidence = trk.SensingConfidence;
                decision.DetectionLevel = trk.Detection;

                // v1 SensingEvaluator:71-77. The four RAW intrinsic factors, before concealment is
                // combined in - "vis=0.62" is useless on its own and "vis=0.62 hiding=0.30 camo=0.10"
                // tells you which subsystem to look at. All plain float/bool stores, so they are
                // written unconditionally; it is the STRINGS that cost, and there are none here.
                decision.Debug.Visibility = p.Visibility;
                decision.Debug.Noise = p.Noise;
                decision.Debug.Hiding = p.Hiding;
                decision.Debug.Camo = p.Camo;
                decision.Debug.CanSee = decision.CanSee;
                decision.Debug.CanHear = decision.CanHear;
                decision.Debug.CanSense = decision.CanSense;

                // =========================================================================
                // PHASE 2 - SAMPLING (v1's phase 3, hoisted; see below)
                // =========================================================================
                // v1 sampled health and distance at phase 3, AFTER the state transitions. Nothing in
                // the state ladder reads health or distance - it is a pure function of the detection
                // level and the previous rung - so running the sample one step earlier is
                // behaviour-identical, and it has to be, because the evaluators now RECEIVE these
                // values instead of fishing them off a shared record.
                //
                // v1's homes for these were AwarenessData.SelfHealthPercent, .PlayerHealthPercent
                // and .TargetDistance. Two of the three were dead (survey §2), and the live one was
                // read by the flee and combat evaluators. In v2 they are per-evaluation inputs, not
                // memory, so they go in the input struct - not on Track (they are not memory of the
                // pair) and not on CreatureState (TargetHealth and Distance are per-PLAYER, and
                // putting a per-player value on the creature is v1's whole defect in miniature).
                BrainInput bi;
                bi.Cfg = SOMConfig.Active;
                bi.Dt = dt;
                bi.Now = now;
                bi.SelfHealth = HealthFraction(self);
                bi.TargetHealth = HealthFraction(p.Player);

                // Reuse Perception's measurement rather than taking a second Vector3.Distance: it is
                // the same two root positions and a second call is a second chance to measure from
                // the aim point by accident. float.MaxValue - v1's AwarenessData default - when
                // there is no pose to measure to, so a distance test reads "unreachably far" rather
                // than "standing on top of me".
                bi.Distance = per.Evaluated
                    ? per.Distance
                    : (p.PoseValid ? Vector3.Distance(cs.Tf.position, p.Position) : float.MaxValue);

                // A negative census is nonsense; clamp rather than trust. Zero is the floor and
                // means "no group behaviour", never "assume a group".
                bi.NearbyAllies = nearbyAllies > 0 ? nearbyAllies : 0;
                bi.InGroup = inGroup;

                // Published here rather than left to the evaluators that happen to read them. The
                // brain took the sample, so the brain reports it; an evaluator that is skipped or
                // rewritten must not be able to take the diagnostic with it.
                decision.Debug.SelfHealthPercent = bi.SelfHealth;
                decision.Debug.PlayerHealthPercent = bi.TargetHealth;
                decision.Debug.NearbyAlliesCount = bi.NearbyAllies;

                // =========================================================================
                // PHASE 3 - STATE TRANSITIONS
                // =========================================================================
                // The hysteresis ladder, ported verbatim. It must move the rung through
                // Track.EnterState and never by assigning Track.State: EnterState is the only thing
                // that zeroes the dwell timer and re-arms the once-per-entry flee roll, and it
                // no-ops on a re-entry so an unconditional call does not keep resetting the dwell.
                StateEvaluator.EvaluateStateTransitions(cs, in p, in dir, ref trk, bi.Cfg, decision, bi.Dt);

                // THE FORCE-ALERT FLOOR, RE-APPLIED. Perception applies it at the end of the sensing
                // pass, but the ladder runs afterwards and is allowed to LOWER the rung, so a floor
                // applied only there is overwritten on every evaluation. Perception.ApplyForceAlert
                // documents this second call site by name. It is idempotent and a single field test
                // when the directive is absent, which is very nearly every creature.
                //
                // Note what it deliberately does NOT do: it raises the RUNG, never Track.Detection.
                // Pinning detection would mean that the moment the directive is withdrawn the track
                // holds a level it never earned and decays from maximum, so the creature keeps
                // hunting for several seconds after the mod that asked for it changed its mind.
                Perception.ApplyForceAlert(ref trk, in dir);

                // Re-synced from the track after the floor, not left to whatever the evaluator
                // wrote. The track is the authority; the decision is a report of it.
                decision.State = trk.State;
                decision.Debug.State = trk.State;
                decision.Debug.DetectionLevel = trk.Detection;

                // =========================================================================
                // PHASE 4 - FLEEING
                // =========================================================================
                // Reads SelfHealth and the rung; writes decision.Flee and decision.FleeConfidence.
                // THE ROLL MUST BE RATE-CORRECTED. v1 re-rolled `Lerp(0.7, 0, health) > Random.value`
                // on every evaluation, so the real per-second flee probability was a function of how
                // often the creature happened to be evaluated - and any tiered scheduler, including
                // v2's, changes that rate by distance. Distant creatures would be braver than near
                // ones for reasons that have nothing to do with the design. Track.FleeRolled and
                // Track.FleeRollPassed exist for the sanctioned fix: roll once per state entry and
                // remember the answer. EnterState re-arms them.
                FleeEvaluator.EvaluateFleeing(cs, in p, in dir, ref trk, bi.Cfg, decision);

                // =========================================================================
                // PHASE 5 - MOVEMENT
                // =========================================================================
                // Also produces decision.ShouldSearch, decision.SearchTarget and
                // decision.ShouldGiveUp, all three of which phase 8 reads. Anything steering at
                // Track.LastKnownPosition must gate on Track.HasEverSeen - it is Vector3.zero on a
                // fresh track and the world origin is a real, reachable place.
                MovementEvaluator.EvaluateMovement(cs, in p, in dir, ref trk, bi.Cfg, decision);

                // =========================================================================
                // PHASE 6 - COMBAT
                // =========================================================================
                CombatEvaluator.EvaluateCombat(cs, in p, in dir, ref trk, bi.Cfg, decision);

                // =========================================================================
                // PHASE 7 - GROUP
                // =========================================================================
                // v1's phase 5 ("nearby allies") was an empty comment - the census came from a
                // separate coroutine on a separate cadence - and its phase 8 read that census. v2
                // hands the census in on BrainInput and this phase decides only whether to ASK for
                // help. It performs nothing: no physics query, no writes to other creatures.
                // cs.Group, not a local: the ally-call deadline is per CREATURE, not per track.
                // Passing per-track storage here would let a creature tracking four players call
                // for help four times as often as one tracking a single player. See CreatureState.Group.
                GroupEvaluator.EvaluateGroupBehavior(cs, in p, in dir, ref trk, bi.Cfg, decision,
                                                     ref cs.Group, bi.Now);

                // =========================================================================
                // PHASE 8 - PRIMARY ACTION
                // =========================================================================
                DetermineAction(decision);

                // =========================================================================
                // PHASE 9 - FINALISATION
                // =========================================================================
                // v1's phase 10 also copied CanSense/CanSee/CanHear from the decision back onto the
                // awareness record, and was the ONLY writer of the three flags the sense patches
                // read. There is nothing to copy in v2: Perception wrote them straight onto the
                // track in phase 1, and the track is what the patches read.
                FinalizeDecision(ref trk, in bi, decision);

                // Self-gating and transition-keyed inside the debugger, so this costs one bool test
                // with debug off. LogDetection is NOT called here - Perception already emits it at
                // the point the detection level is actually computed, and calling it twice would
                // consume the transition slot and suppress the real line.
                StealthDebugger.LogCombat(self, decision.Combat.ShouldAttack,
                                          decision.Combat.AggressionLevel, decision.Combat.FavorDefense);

                return true;
            }
            catch (Exception ex)
            {
                ReportOnce("StealthBrain.Evaluate", ex);

                // Back to pristine. A half-filled decision is worse than none: it would carry this
                // evaluation's sensing next to the previous phase set's behaviour, and the caller
                // has no way to tell. All-default is the vanilla floor (rule 8).
                decision.Reset();
                return false;
            }
        }

        // =============================================================================
        // PHASE 8 - ACTION DETERMINATION
        // =============================================================================

        /// <summary>
        /// v1 <c>StealthBrain.DetermineAction</c>, ladder for ladder.
        ///
        /// TWO THINGS ARE DELIBERATELY ABSENT, and both were in v1's body:
        ///
        /// <c>data.TimeInCurrentAction += Time.deltaTime</c> - a field nothing ever read, accumulated
        /// in the wrong unit (the frame delta rather than the evaluation delta) and never reset by
        /// anything, so it measured time since the creature was first evaluated. There is no v2 home
        /// for it and it is not recreated. <c>Track.TimeInCurrentState</c> is the real dwell clock.
        ///
        /// <c>BehaviorSystem.CallNearbyAllies(...)</c> - the side effect that made this a decider AND
        /// an actor. See the type comment. The intent survives on
        /// <see cref="StealthDecision.GroupBehavior"/>; the gate v1 applied AT THAT CALL SITE
        /// (<c>state &gt;= Alerted</c>) is applied to the INTENT here instead, so what the act layer
        /// receives is exactly what v1 would have executed rather than a flag it has to re-qualify
        /// against a rule living in another package.
        /// </summary>
        private static void DetermineAction(StealthDecision d)
        {
            AIBehaviorAction action;

            if (d.Flee.ShouldFlee)
            {
                // Both of v1's flee branches set IsStrategicRetreat, so AIBehaviorAction.Flee was
                // unreachable in v1. The branch is kept exactly as written rather than "corrected":
                // a flee evaluator that ever stops setting the flag should get v1's other answer,
                // not a surprise.
                action = d.Flee.IsStrategicRetreat ? AIBehaviorAction.StrategicRetreat : AIBehaviorAction.Flee;
            }
            else if (d.ShouldGiveUp || d.State == VanillaAlertness.Unaware)
            {
                action = AIBehaviorAction.Idle;
            }
            else if (d.State == VanillaAlertness.Suspicious)
            {
                action = d.ShouldSearch ? AIBehaviorAction.Search : AIBehaviorAction.Investigate;
            }
            else if (d.State == VanillaAlertness.Alerted)
            {
                action = d.CanSense ? AIBehaviorAction.Pursue : AIBehaviorAction.Search;
            }
            else if (d.State == VanillaAlertness.Engaged)
            {
                action = AIBehaviorAction.Attack;
            }
            else
            {
                // Unreachable: the four rungs above are the whole enum. v1 had no final else and
                // simply left the PERSISTED action untouched, which is not an option on an instance
                // that was Reset at the top of the evaluation - and "keep last evaluation's action"
                // is the wrong answer anyway on a decision object shared between players.
                action = AIBehaviorAction.Idle;
            }

            d.RecommendedAction = action;

            // v1 gated the ally call itself on `CallForHelp && CurrentState >= Alerted`. The group
            // evaluator's own branches already imply the rung, so this normally does nothing; it is
            // here so that the emitted intent is internally consistent no matter what the evaluator
            // sets, because an act layer that trusted a CallForHelp raised at Suspicious would have
            // a creature shouting for help about a noise it has not identified.
            if (d.GroupBehavior.CallForHelp && d.State < VanillaAlertness.Alerted)
            {
                d.GroupBehavior.CallForHelp = false;
                d.GroupBehavior.CoordinatedAttack = false;
                d.GroupBehavior.AlertRadius = 0f;
                d.GroupBehavior.MinAlliesForGroupAction = 0;
            }

            // Written after the gate, so the diagnostic reports the intent that was EMITTED rather
            // than the one that was proposed. v1 wrote these inside the group phase, i.e. before its
            // own gate, and the two could disagree.
            d.Debug.ShouldCallForHelp = d.GroupBehavior.CallForHelp;
            d.Debug.AlertRadius = d.GroupBehavior.AlertRadius;
        }

        // =============================================================================
        // PHASE 9 - FINALISATION
        // =============================================================================

        /// <summary>
        /// v1 <c>StealthBrain.FinalizeDecision</c>, with the always-zero confidence bug fixed and the
        /// unconditional trace string gated.
        ///
        /// THE BUG, FOR THE RECORD. v1 read <c>decision.Confidence = Clamp01(data.LastConfidence)</c>
        /// and then wrote <c>data.LastConfidence = decision.Confidence</c> - the field it had just
        /// read, and the only writer of it. The real value, computed in the sensing evaluator as
        /// <c>decision.SensingConfidence</c>, was never fed in. <c>Confidence</c> was therefore a
        /// permanent 0.0 for the whole 1.x line and <c>Debug.OverallConfidence</c> was never written
        /// at all (brain survey §2). v2 carries the sensing confidence on
        /// <see cref="Track.SensingConfidence"/> - which is also what the frozen
        /// <c>AwarenessData.LastConfidence</c> projection reads - and this method is where it lands
        /// on the decision.
        /// </summary>
        private static void FinalizeDecision(ref Track trk, in BrainInput bi, StealthDecision d)
        {
            // SensingMath.Clamp01, not Mathf's: Unity's returns NaN unchanged, because NaN fails
            // both of its ordered comparisons. A NaN confidence would sail through every consumer's
            // threshold test silently. SoM's collapses every non-finite value to 0.
            d.Confidence = SensingMath.Clamp01(trk.SensingConfidence);

            // Every arm is an interned literal, so this allocates nothing even though it runs on
            // every evaluation. v1's two flee arms were written as hole-free `$"..."`, which the
            // compiler folds to the same constants; they are plain literals here.
            d.DecisionReason = GenerateDecisionReason(d);
            d.Debug.DecisionReason = d.DecisionReason;
            d.Debug.OverallConfidence = d.Confidence;

            // Two of the three debug fields Decision.cs records as "never written by any v1
            // evaluator". They are cheap here and a debug overlay that renders the search target
            // without them is guessing. Null, not Vector3.zero, when the pair has never been sensed:
            // the nullable IS the distinction, and world origin is a real place.
            d.Debug.LastKnownPosition = trk.HasEverSeen ? (Vector3?)trk.LastKnownPosition : null;
            d.Debug.SearchTarget = d.SearchTarget;

            // Stamped for diagnostics and for the frozen field set. NOT a freshness test on a
            // recycled instance - Reset() puts it back to 0 and 0 is a real frame number at session
            // start, so it cannot distinguish "not filled in" from "filled in on frame 0".
            // Freshness belongs to the scheduler, which knows when it last evaluated the pair.
            d.FrameCounter = Time.frameCount;

            // THE SINGLE LARGEST ALLOCATION SOURCE IN v1, NOW BEHIND A GATE. v1 built this six-hole
            // interpolated string on every evaluation of every creature, in release, with debug
            // switched off - roughly 600-700 bytes of boxes, format strings and array each time,
            // never printed (brain survey §4.1 row 2). On net472 there is no
            // DefaultInterpolatedStringHandler, so `$"..."` lowers to string.Format(string, object[])
            // and every value is boxed; the string BUILDING is the cost, not the writing, which is
            // why the gate has to be at the call site and cannot live inside the debugger.
            //
            // The layout is v1's, field for field, so anything grepping a saved log still matches.
            if (StealthDebugger.AIDebugEnabled)
            {
                d.Debug.FullDecisionTrace =
                    $"[State:{d.State}|Det:{d.DetectionLevel:F2}|Act:{d.RecommendedAction}|HP:{bi.SelfHealth:P}|Flee:{d.Flee.ShouldFlee}|Allies:{bi.NearbyAllies}]";
            }
        }

        /// <summary>
        /// v1 <c>StealthBrain.GenerateDecisionReason</c>, verbatim - same order, same conditions,
        /// same strings.
        ///
        /// THE STRINGS ARE SURFACED, so they are API in everything but name: the stealth HUD and the
        /// debugger both display them, and <c>AwarenessSystem.Project</c> reproduces the same set for
        /// the frozen <c>AwarenessData.LastDecisionReason</c> field. Changing the wording here
        /// silently desynchronises the two views of the same creature.
        ///
        /// Written as a switch statement over literals rather than v1's switch EXPRESSION purely as
        /// a spelling choice; the branches and the results are identical.
        /// </summary>
        private static string GenerateDecisionReason(StealthDecision d)
        {
            if (d.Flee.ShouldFlee) return d.Flee.IsStrategicRetreat ? "Strategic retreat" : "Fleeing";
            if (d.ShouldGiveUp) return "Giving up - lost target";

            switch (d.State)
            {
                case VanillaAlertness.Unaware:
                    return "Unaware - idle";

                case VanillaAlertness.Suspicious:
                    return d.CanHear ? "Suspicious - heard sound" : "Suspicious - investigating";

                case VanillaAlertness.Alerted:
                    return d.CanSee ? "Alerted - pursuing" : "Alerted - searching";

                case VanillaAlertness.Engaged:
                    return d.GroupBehavior.CallForHelp ? "Engaged - calling allies" : "Engaged - attacking";

                default:
                    return "Unknown state";
            }
        }

        // =============================================================================
        // SAMPLING HELPERS
        // =============================================================================

        /// <summary>
        /// Health as a 0..1 fraction, or 1 (unhurt) for anything unreadable.
        ///
        /// WHY 1 AND NOT 0. Cross-cutting rule 8 is about PERCEPTION, and health is not a perception
        /// term - but the direction still matters, and 1 is the one that changes nothing. The only
        /// consumers are the flee and combat evaluators, and both treat LOW health as the trigger
        /// for SoM-specific behaviour (retreat, defensive stance). Reading 1 therefore means "SoM
        /// adds no flee override", leaving vanilla's own <c>m_fleeIfLowHealth</c> in sole charge,
        /// which is the vanilla-equivalent outcome. Reading 0 would make every creature whose health
        /// could not be read run away, which is a behaviour SoM invented out of a failed lookup.
        /// The compat projection's private copy of this helper answers the same way for the same
        /// reason; the two must not diverge.
        ///
        /// Both vanilla getters dereference <c>m_nview</c> without a guard (L9323, L9382) and throw
        /// on a character whose Awake has not completed, so the null test is not decoration. Both are
        /// ZDO reads, so they are correct for a remote player as well as an owned creature. v1
        /// divided without guarding either operand: a zero max health produced an infinity and a
        /// missing one a NaN, and every threshold comparison against a NaN is false, so the flee
        /// logic would silently never fire again for that creature.
        /// </summary>
        public static float HealthFraction(Character c)
        {
            // Unity's overloaded ==, so a destroyed wrapper is caught as well as a null reference.
            if (c == null) return 1f;
            if (c.m_nview == null) return 1f;

            float max = c.GetMaxHealth();
            if (max <= 0f || float.IsNaN(max)) return 1f;

            float current = c.GetHealth();
            if (float.IsNaN(current)) return 1f;

            return SensingMath.Clamp01(current / max);
        }

        // =============================================================================
        // ERROR REPORTING
        // =============================================================================

        // One error line per site, then silence for the session. A brain that throws throws for
        // every creature against every player at scheduler cadence; unthrottled that is tens of
        // thousands of lines a minute and it buries the one stack trace that could be acted on.
        // Runtime's own reporter is private and Runtime.Guard cannot be used here (see the entry
        // point), so the pattern is repeated rather than shared - the same choice Perception,
        // Directives and AwarenessSystem each made, for the same reason.
        private static readonly HashSet<string> _reported = new HashSet<string>();

        private static void ReportOnce(string site, Exception ex)
        {
            if (!_reported.Add(site)) return;

            ShadowsOfMidgard.Log?.LogError(
                $"[SoM] Exception in {site} (further occurrences suppressed) - the affected creature " +
                $"falls back to the vanilla floor for this evaluation: {ex}");
        }

        /// <summary>Clears the suppression set so a reload reports fresh failures. Teardown only.</summary>
        public static void ResetErrorSuppression() => _reported.Clear();
    }
}
