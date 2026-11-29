using System;
using System.Collections.Generic;
using UnityEngine;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // THE FROZEN v1 CONTRACT SURFACE, PROJECTED OVER v2 STATE
    // =====================================================================================
    //
    // WHAT THIS FILE IS. v1 exposed exactly two things that another mod could reach by name:
    // `public class AwarenessData` and `public static class AwarenessSystem`. Old builds of
    // MistsofAvalor and DvergrAllies are in the wild, cannot be recompiled, and resolve these by
    // fully-qualified name through reflection, then read FIELDS off the instance. So the type
    // names, the namespace, the member names, the field names, the field TYPES and the field ORDER
    // are all load-bearing, and none of them may change - not to "improve" a name, not to promote
    // a field to a property (a probe asking for a FieldInfo finds nothing on a property), not to
    // reorder for tidiness.
    //
    // IT IS READ-ONLY, AND THAT IS A DECISION, NOT AN OVERSIGHT. Nothing writes into AwarenessData
    // any more. MistsofAvalor 0.1.2 deleted the entire guard layer that used to (verified facts
    // §2.4: `Compat\AvalorStealthGuards.cs` no longer exists, and `AvalorStealthCompat.cs` mentions
    // these types only in past-tense comments). Both surviving siblings now do exactly what
    // DvergrAllies does - stamp `SoMStealthExempt`, owner-gated, on a timer - and nothing else.
    // So SoM PUBLISHES to this surface and does not read it back. An external write lands on a
    // cached row and is silently overwritten by the next refresh: neither honoured nor fought.
    //
    // The `Compat/ExternalPin.cs` machinery an earlier design called "the single highest-leverage
    // compat decision in v2" is deliberately NOT built here. It exists to read foreign writes into
    // AwarenessData back as authoritative input; with no writer left it would ship as dead code
    // carrying a permanent correctness burden - shadow copies of every field on every creature
    // pass, forever, to tell SoM's own writes from somebody else's. The plan rejects it by name.
    //
    // -------------------------------------------------------------------------------------
    // THIS IS A LOSSY VIEW. READ THIS BEFORE CONSUMING ANYTHING BELOW.
    // -------------------------------------------------------------------------------------
    //
    // v1 kept ONE detection level, ONE alertness state and ONE last-known position per creature,
    // all computed against `Player.m_localPlayer` and nothing else. That is the central defect the
    // v2 overhaul exists to fix: perception is a relation between an observer and a target, so v2
    // keeps a `Track` per (creature, player) pair in a `TrackTable`.
    //
    // A one-value-per-creature shape cannot represent that, so the projection MUST choose a player.
    // IT ANSWERS FOR THE MOST-DETECTED PLAYER - `TrackTable.TryGetBest`, the highest `Detection`.
    // Every per-player field below (DetectionLevel, CurrentState, LastKnownPosition, CanSee,
    // CanHear, CanSense, TimeSinceSeen, TimeInCurrentState, TargetDistance, PlayerHealthPercent,
    // LastConfidence and everything derived from them) describes THAT ONE PLAYER and nobody else.
    //
    // A consumer that needs per-player truth MUST NOT use this type. Use the v2 interop surface -
    // the replicated per-creature digest and `SoMInterop` (plan WP-8), which carry a row per
    // tracked player keyed on the stable `long` from `Player.GetPlayerID()`. This surface exists so
    // that code written against v1 keeps working, not so that new code can be written against it.
    //
    // WHY `TryGetBest` AND NOT `HighestState()`. TrackTable exposes both, and they can disagree:
    // the ladder has hysteresis, so a track decaying from 0.45 to 0.35 is still Alerted while a
    // track climbing to 0.38 has not yet escalated - the highest-detection track is not always the
    // highest-state track. The projection uses the best-detection track for EVERY field including
    // CurrentState, because the alternative produces an incoherent row: a consumer reading
    // CurrentState=Engaged next to DetectionLevel=0.08 next to a LastKnownPosition from a third
    // player has been handed three different players' stories and no way to tell. One row, one
    // player, internally consistent. The creature-level question - "is this thing alerted at all" -
    // already has a correct creature-level answer in vanilla's own `BaseAI.IsAlerted()`, which
    // WP-7 drives from `HighestState()`; ask that instead of this field.
    // =====================================================================================

    /// <summary>
    /// FROZEN PUBLIC API. The v1 per-creature awareness record, field for field, in v1 order.
    ///
    /// Public and deliberately NOT sealed - v1's was not sealed and a subclass in a consumer's
    /// assembly would break on the change. Every member is a FIELD, not a property, for the same
    /// reason: the known consumers reflect for `FieldInfo`, and a property yields nothing.
    ///
    /// `AggressionLevel` is appended on the end. Appending rather than inserting keeps every
    /// existing field at its v1 declaration index, which matters because
    /// <c>Type.GetFields()</c> returns members in metadata order on the runtimes SoM ships against
    /// and at least one consumer pattern walks that array positionally.
    ///
    /// DO NOT WRITE TO AN INSTANCE YOU DID NOT CREATE. The instance handed out by
    /// <see cref="AwarenessSystem.GetData"/> for a tracked creature is SoM's cached projection row
    /// and is rewritten in full on the next read. Writes are not honoured and not detected.
    /// </summary>
    public class AwarenessData
    {
        // Detection
        public float DetectionLevel = 0f;
        public Vector3 LastKnownPosition = Vector3.zero;
        public float TimeSinceSeen = 0f;

        // Sensed Target Overrides
        public bool CanSense = false;
        public bool CanSee = false;
        public bool CanHear = false;

        // State
        public VanillaAlertness CurrentState = VanillaAlertness.Unaware;
        public AIBehaviorAction CurrentAction = AIBehaviorAction.Idle;

        // Movement
        public Vector3 DesiredDirection = Vector3.zero;
        public float DesiredSpeed = 0f;
        public bool ShouldRun = false;
        public Vector3 FleeDirection = Vector3.zero;

        // Group behavior
        public int NearbyAlliesCount = 0;
        public float TimeUntilNextAllyCall = 0f;
        public bool IsPartOfGroup = false;

        // Combat
        public TargetPriority TargetPriority = TargetPriority.None;
        public float TargetDistance = float.MaxValue;
        public float PlayerHealthPercent = 1f;
        public float SelfHealthPercent = 1f;

        // Fleeing
        public FleeReason CurrentFleeReason = FleeReason.None;
        public float FleeStartHealth = 1f;
        public float TimeSpentFleeing = 0f;

        // Timing
        public float TimeInCurrentState = 0f;
        public float TimeInCurrentAction = 0f;
        public int FramesSinceLastEval = 0;
        public float LastEvalTime = 0f;

        // Debugging
        public string LastDecisionReason = "";
        public float LastConfidence = 0f;

        // ---------------------------------------------------------------------------------
        // APPENDED IN v2. Everything above this line is v1 verbatim.
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// How hard this creature is currently pressing an attack, 0..1. v1 computed the same
        /// number in <c>CombatEvaluator</c> and put it on <c>CombatDirective.AggressionLevel</c>,
        /// where nothing outside the decision could reach it; the plan asks for it on the record.
        /// Same ladder v1 used: Engaged 1.0, Alerted 0.7, Suspicious 0.3, otherwise 0.
        /// </summary>
        public float AggressionLevel = 0f;
    }

    /// <summary>
    /// FROZEN PUBLIC API. v1's awareness store, re-expressed as a projection over v2 state.
    ///
    /// Every v1 public static survives with its v1 signature: <see cref="GetData"/>,
    /// <see cref="GetAllTrackedCharacters"/>, <see cref="Clear"/>, <see cref="ClearAll"/>,
    /// <see cref="GetAllData"/> and <see cref="HasLineOfSight"/>. The last two were dropped by one
    /// v2 design without being scored; both are v1 public API and both stay.
    ///
    /// =====================================================================================
    /// WHERE THE VALUES COME FROM
    /// =====================================================================================
    /// Nowhere in this file is a fact stored. Every read resolves the creature through
    /// <see cref="CreatureRegistry"/> and projects its live <see cref="TrackTable"/>. There is no
    /// parallel dictionary of awareness that the simulation writes and consumers read, because a
    /// second store is a second source of truth and the two drift the first time somebody adds a
    /// field to one of them. v1 had exactly that store, and it is also what leaked: a
    /// <c>Dictionary&lt;Character, AwarenessData&gt;</c> pinned a destroyed Unity wrapper for every
    /// creature the mod had ever touched, for the life of the process (brain survey §4.7).
    ///
    /// =====================================================================================
    /// THE CACHE, AND WHY IT IS NOT A SECOND STORE
    /// =====================================================================================
    /// One <see cref="AwarenessData"/> instance is kept per REGISTERED creature and rewritten in
    /// full on read, at most once per frame per creature. That is a memo, not a store: it holds no
    /// information that is not recomputed from the registry, and dropping the whole thing at any
    /// moment changes nothing but the allocation count.
    ///
    /// It exists because v1's shape invites hot calls. `GetData` was reached from seven patch sites
    /// at up to 20 Hz per creature, and returning a fresh object from each of those would be
    /// hundreds of allocations a second in a mod whose stated budget is zero steady-state
    /// allocation on per-frame paths. The once-per-frame refresh gate makes repeated reads within a
    /// frame free, which is the actual call pattern - a consumer typically reads several fields off
    /// the record and may call `GetData` again rather than hold the reference.
    ///
    /// THE CACHE HOLDS NO UNITY REFERENCES. It is keyed on the creature's instance id, not on the
    /// <c>Character</c>, so a creature that is destroyed while a row is cached leaves behind a bare
    /// 120-byte managed object rather than a pinned destroyed wrapper - the v1 leak cannot recur
    /// here even if the sweep below never ran. The sweep runs anyway.
    ///
    /// UNREGISTERED, NULL AND DESTROYED CREATURES GET A FRESH INSTANCE, NEVER A SHARED ONE
    /// (cross-cutting rule 10). A single static "empty" record would be handed to every caller at
    /// once, and the first consumer to write into it - which is legal, it is a public mutable class
    /// - would poison every other creature's answer, from a code path nobody would think to look
    /// at. A fresh allocation for a creature SoM is not simulating is the correct price, and it is
    /// paid only on a path that is answering "SoM knows nothing about this".
    ///
    /// =====================================================================================
    /// THREADING AND LIFETIME
    /// =====================================================================================
    /// Main thread only: it reads <c>Time.time</c>, Unity transforms and the registries. The
    /// returned record is valid until the next read of the same creature - copy what you need
    /// rather than holding the reference across frames.
    /// </summary>
    public static class AwarenessSystem
    {
        // =============================================================================
        // CACHE
        // =============================================================================

        // The projection row plus the frame it was computed on. A class rather than a struct
        // because the dictionary value is mutated in place on every refresh, and a struct value
        // would have to be read out, modified and written back on every single read.
        private sealed class Row
        {
            public readonly AwarenessData Data = new AwarenessData();

            // int.MinValue rather than 0 or -1: Time.frameCount is 0 on the very first frame of a
            // session, and a row created then must still refresh on that frame.
            public int Frame = int.MinValue;
        }

        // Keyed on the creature's instance id. See KeyOf for why that spelling and not the
        // Character itself.
        private static readonly Dictionary<int, Row> _rows = new Dictionary<int, Row>(64);

        // Sweep scratch. Reused, never handed out, cleared after every use - these are SoM-internal
        // and never escape this file, so rule 10 is not in play for them.
        private static readonly HashSet<int> _liveIds = new HashSet<int>();
        private static readonly List<int> _deadIds = new List<int>();

        private static int _sweptVersion = int.MinValue;
        private static float _lastSweepTime = float.NegativeInfinity;

        /// <summary>
        /// Floor on how often the reclaim sweep may run. The sweep is O(registry + cache), and at
        /// the 200-creature design ceiling a zone load bumps
        /// <see cref="CreatureRegistry.StructuralVersion"/> dozens of times in one tick; without a
        /// floor, a consumer polling GetData every frame during that load would pay a full sweep
        /// per frame. Two seconds matches the registry's own sweep period, so a row for a dropped
        /// creature outlives its creature by at most one registry period plus this one, and it is
        /// inert the whole time - GetData resolves through the registry, not through the cache.
        /// </summary>
        private const float SweepMinInterval = 2f;

        // =============================================================================
        // THE v1 SURFACE
        // =============================================================================

        /// <summary>
        /// The projected awareness record for <paramref name="c"/>.
        ///
        /// NEVER NULL AND NEVER THROWS - not for a null argument, not for a destroyed Character,
        /// not before the registry exists, not for a creature SoM has never seen, and not if the
        /// projection itself blows up. Every one of those answers is a freshly defaulted instance.
        ///
        /// That guarantee is load-bearing rather than defensive politeness: a consumer reflecting
        /// this method in and calling it does not null-check the result (v1's own call sites did
        /// not either), and an exception thrown here surfaces inside whatever patch body the
        /// consumer called from. The compat handoff document is explicit that exemption must NOT be
        /// expressed by returning null from here - it looks like a clean opt-out and is an NRE in
        /// somebody else's assembly.
        ///
        /// A record for a creature SoM is not simulating reads as the vanilla floor: no detection,
        /// Unaware, nothing sensed, never seen. That is the correct answer, not a placeholder -
        /// "SoM holds no opinion" and "SoM says this creature is oblivious" are the same statement
        /// as far as this surface can express, and the floor direction is the safe one (rule 8).
        /// </summary>
        public static AwarenessData GetData(Character c)
        {
            // Unity's overloaded == on purpose: it catches a destroyed Character as well as a null
            // reference. `c is null` and `ReferenceEquals(c, null)` both bypass it and would march
            // on into a destroyed object.
            if (c == null) return new AwarenessData();

            try
            {
                float now = Time.time;
                SweepIfRegistryChanged(now);

                if (!CreatureRegistry.TryGet(c, out CreatureState st) || st == null || st.Retired)
                {
                    // Self-healing: a creature that has left the registry drops its row here, on
                    // the very next read, without waiting for the sweep.
                    if (_rows.Count != 0) _rows.Remove(KeyOf(c));
                    return new AwarenessData();
                }

                int key = KeyOf(c);
                if (!_rows.TryGetValue(key, out Row row))
                {
                    row = new Row();
                    _rows[key] = row;
                }

                // Refresh at most once per frame. The tracks are only advanced by the scheduler's
                // Update, so a second read in the same frame cannot observe anything new; the worst
                // case is a caller reading in FixedUpdate before the scheduler has run and seeing
                // the previous frame's row, which is one frame of staleness on a surface whose
                // whole purpose is a coarse summary.
                int frame = Time.frameCount;
                if (row.Frame != frame)
                {
                    row.Frame = frame;
                    Project(row.Data, st);
                }

                return row.Data;
            }
            catch (Exception ex)
            {
                // Rule 10: a call that cannot be answered returns a FRESH instance, never a shared
                // one. Rule 8: the fresh instance reads as the vanilla floor.
                ReportOnce("AwarenessSystem.GetData", ex);
                return new AwarenessData();
            }
        }

        /// <summary>
        /// Every creature SoM is currently simulating.
        ///
        /// A SNAPSHOT, not a live view. v1 returned <c>Dictionary.Keys</c> directly, so a consumer
        /// enumerating it while anything called <c>GetData</c> got an
        /// <c>InvalidOperationException</c> from inside its own foreach - v1's own
        /// <c>CoroutineManager</c> copied the result into a fresh List on the very next line
        /// precisely to dodge that. Returning the copy from here removes the trap for everybody.
        ///
        /// Allocates one List per call. Deliberately NOT pooled: handing a pooled list to another
        /// mod is exactly the shared mutable scratch rule 10 forbids - it would be recycled under
        /// the caller the moment SoM returned it to the pool. This is a diagnostic and UI-cadence
        /// call, not a per-frame one.
        /// </summary>
        public static IEnumerable<Character> GetAllTrackedCharacters()
        {
            try
            {
                int count = CreatureRegistry.Count;
                List<Character> result = new List<Character>(count);

                for (int i = 0; i < count; i++)
                {
                    CreatureState st = CreatureRegistry.At(i);
                    if (st == null || st.Retired) continue;

                    Character c = st.Creature;
                    if (c == null) continue;   // Unity operator: skips destroyed wrappers too.

                    result.Add(c);
                }

                return result;
            }
            catch (Exception ex)
            {
                ReportOnce("AwarenessSystem.GetAllTrackedCharacters", ex);
                return new List<Character>();
            }
        }

        /// <summary>
        /// Every simulated creature paired with its projected record, each one refreshed at the
        /// moment of this call.
        ///
        /// Non-empty as soon as the registry holds anything, which is the acceptance criterion for
        /// this package. It enumerates the REGISTRY rather than the row cache, so a consumer can
        /// never see a creature that SoM has stopped simulating, and a creature that has never been
        /// read individually still appears here.
        ///
        /// Same snapshot and same no-pooling reasoning as <see cref="GetAllTrackedCharacters"/>.
        /// </summary>
        public static IEnumerable<KeyValuePair<Character, AwarenessData>> GetAllData()
        {
            try
            {
                int count = CreatureRegistry.Count;
                List<KeyValuePair<Character, AwarenessData>> result =
                    new List<KeyValuePair<Character, AwarenessData>>(count);

                for (int i = 0; i < count; i++)
                {
                    CreatureState st = CreatureRegistry.At(i);
                    if (st == null || st.Retired) continue;

                    Character c = st.Creature;
                    if (c == null) continue;

                    // Through GetData rather than Project() direct, so the frame gate, the cache
                    // and the failure behaviour are the same ones a per-creature reader sees.
                    // Two implementations of "produce a record" is how the enumerated view and the
                    // single view start disagreeing about the same creature.
                    result.Add(new KeyValuePair<Character, AwarenessData>(c, GetData(c)));
                }

                return result;
            }
            catch (Exception ex)
            {
                ReportOnce("AwarenessSystem.GetAllData", ex);
                return new List<KeyValuePair<Character, AwarenessData>>();
            }
        }

        /// <summary>
        /// Drops the cached projection row for this creature.
        ///
        /// WHAT IT DOES NOT DO, ON PURPOSE: it does not unregister the creature, does not clear its
        /// tracks and does not touch anything SoM is simulating. v1's <c>Character.OnDestroy</c>
        /// patch called this to reclaim a dictionary entry; in v2 creature lifetime belongs to
        /// <see cref="CreatureRegistry"/> and its sweep. Letting a frozen, externally callable
        /// entry point tear down simulation state would hand any mod - or any leftover v1-era patch
        /// - the ability to wipe a creature's detection memory by accident, with no diagnostic.
        /// The next <see cref="GetData"/> rebuilds the row from live state regardless, so calling
        /// this is at worst one wasted allocation.
        ///
        /// Uses <c>ReferenceEquals</c> for its null test rather than the Unity <c>==</c> operator.
        /// v1 used <c>!=</c>, which reports a DESTROYED object as null, so v1's Clear silently did
        /// nothing for exactly the creatures it was called for - the destroyed ones - and the entry
        /// stayed forever. That is half of the v1 leak. Removing more aggressively cannot be
        /// observed through this API.
        /// </summary>
        public static void Clear(Character c)
        {
            if (ReferenceEquals(c, null)) return;

            try
            {
                _rows.Remove(KeyOf(c));
            }
            catch (Exception ex)
            {
                ReportOnce("AwarenessSystem.Clear", ex);
            }
        }

        /// <summary>
        /// Drops every cached projection row. Call on world unload and plugin teardown.
        ///
        /// As with <see cref="Clear"/>, this clears the projection only - the registries own the
        /// simulation and have their own <c>Clear</c>. Because the cache holds no Unity references,
        /// forgetting to call this leaks nothing that matters; it is here because it is v1 API and
        /// because dropping a few hundred small objects at a world change is tidy.
        /// </summary>
        public static void ClearAll()
        {
            _rows.Clear();
            _liveIds.Clear();
            _deadIds.Clear();
            _sweptVersion = int.MinValue;
            _lastSweepTime = float.NegativeInfinity;
        }

        /// <summary>
        /// Whether <paramref name="c"/> has an unobstructed line of sight to
        /// <paramref name="target"/>, by exactly the rule the live sensing path uses.
        ///
        /// IT MUST BE THE SAME ANSWER AS THE LIVE PATH, so both the mask and both endpoints come
        /// from the one implementation of each:
        ///   - the cast and the layer mask are <see cref="RaycastUtils.HasLineOfSight(Vector3, Vector3)"/>
        ///     over <c>LayerMasks.ViewBlock</c>, which is cross-checked against vanilla's own
        ///     <c>BaseAI.m_viewBlockMask</c> rather than hand-copied the way v1's was;
        ///   - the target endpoint is <see cref="RaycastUtils.GetAimPoint"/>, i.e. vanilla's
        ///     <c>IsCrouching() ? GetCenterPoint() : m_eye.position</c>.
        /// A second copy of either would be a few centimetres or one layer away from vanilla, and
        /// SoM and vanilla would then disagree about the same doorway - a failure that looks like
        /// nothing in a log and like a flickering creature in play.
        ///
        /// THIS IS THE RAW GEOMETRIC TEST ONLY. It is not "can this creature see that player": it
        /// does not consider range, the field-of-view cone, visibility, hiding, camouflage or the
        /// mist gate. v1's name and semantics, kept.
        ///
        /// Returns false for anything it cannot resolve. False means "blocked", which is the
        /// less-perception direction and therefore the safe failure (rule 8); vanilla itself
        /// returns false for a null target.
        /// </summary>
        public static bool HasLineOfSight(Character c, Player target)
        {
            if (c == null || target == null) return false;

            try
            {
                Vector3 eye = ObserverEyePoint(c);

                // The reporting overload, with the endpoints discarded: it resolves the aim point
                // through GetAimPoint and answers false when there is no resolvable target, so the
                // null and malformed-prefab cases are handled in the one place that owns them.
                return RaycastUtils.HasLineOfSight(eye, target, out _, out _, out _);
            }
            catch (Exception ex)
            {
                ReportOnce("AwarenessSystem.HasLineOfSight", ex);
                return false;
            }
        }

        // =============================================================================
        // THE PROJECTION
        // =============================================================================

        /// <summary>
        /// Rewrites <paramref name="d"/> from the creature's live state.
        ///
        /// EVERY FIELD IS WRITTEN ON EVERY CALL, including the ones whose value is a constant. The
        /// row is recycled, so a field left alone silently keeps whatever was there before - the
        /// previous frame's value, or an external mod's write - and the failure looks like a stale
        /// reading that clears itself at random. This is the same discipline
        /// <c>Track.Reset</c> follows and for the same reason.
        ///
        /// No clock is threaded in. Everything time-shaped here is already an absolute stamp or an
        /// accumulator owned by the scheduler (<c>Track.TimeInCurrentState</c>,
        /// <c>CreatureState.LastEvalTime</c>), and re-deriving an age against a projection-time
        /// <c>now</c> would report a number that moved between two reads of an unchanged creature.
        /// </summary>
        private static void Project(AwarenessData d, CreatureState st)
        {
            // -------------------------------------------------------------------------
            // Pull the chosen track. Everything per-player below comes from this one slot.
            // -------------------------------------------------------------------------
            // The slot index is used here and discarded here. Slot indices are not handles - any
            // structural change to the table renumbers them - so one must never cross a frame
            // boundary or reach a queue. This one does not leave the method.

            float detection = 0f;
            VanillaAlertness state = VanillaAlertness.Unaware;
            Vector3 lastKnown = Vector3.zero;

            // Not 0f. Track seeds TimeSinceSeen to NeverSeen (3600 s) rather than v1's 0f, because
            // zero means "seen this instant" and would hand a consumer's search/give-up comparison
            // one free tick of knowledge about a player nobody has ever sensed (rule 8). The
            // no-track case reads the same way as a brand new track, deliberately.
            float timeSinceSeen = Track.NeverSeen;

            bool canSee = false;
            bool canHear = false;
            bool canSense = false;
            float timeInState = 0f;
            float confidence = 0f;
            bool fleeing = false;
            long targetPlayerId = 0L;

            TrackTable tracks = st.Tracks;
            int slot = -1;
            bool haveTrack = tracks != null && tracks.TryGetBest(out slot);

            if (haveTrack)
            {
                ref Track trk = ref tracks.At(slot);

                detection = trk.Detection;
                state = trk.State;
                timeSinceSeen = trk.TimeSinceSeen;
                canSee = trk.CanSee;
                canHear = trk.CanHear;
                canSense = trk.CanSense;
                timeInState = trk.TimeInCurrentState;
                confidence = trk.SensingConfidence;
                targetPlayerId = trk.PlayerId;

                // LastKnownPosition is meaningless until the pair has actually been sensed once -
                // it is Vector3.zero on a fresh track, and the world origin is a real, reachable
                // place. Gating on HasEverSeen also preserves v1's `LastKnownPosition !=
                // Vector3.zero` idiom, which several v1 consumers used as their "do I have
                // anywhere to search" test.
                lastKnown = trk.HasEverSeen ? trk.LastKnownPosition : Vector3.zero;

                // The rate-corrected flee roll (plan WP-5). FleeRolled/FleeRollPassed are armed by
                // Track.EnterState and rolled once per state entry, so a passed roll that is still
                // present means the creature is fleeing in THIS state entry - no re-derivation of
                // the brain's health thresholds is needed to know that much.
                fleeing = trk.FleeRollPassed;
            }

            // -------------------------------------------------------------------------
            // Live reads off the creature and the chosen player.
            // -------------------------------------------------------------------------

            float selfHealth = 1f;
            float playerHealth = 1f;
            float targetDistance = float.MaxValue;

            // st.Alive is the Unity-destroyed test over the cached component references; every
            // dereference below it would otherwise be a MissingReferenceException rather than a
            // null check. A record that fails it is about to be dropped by the registry sweep.
            if (st.Alive)
            {
                selfHealth = HealthFraction(st.Creature);

                if (targetPlayerId != 0L &&
                    PlayerRegistry.TryGet(targetPlayerId, out PlayerProfile profile) &&
                    profile != null)
                {
                    playerHealth = HealthFraction(profile.Player);

                    // profile.Position is the ROOT position, which is what vanilla measures range
                    // from (Vector3.Distance(target.transform.position, me.position), L4597) - not
                    // the aim point. PoseValid gates it because the profile keeps its last known
                    // position rather than zeroing it when the body unloads.
                    if (profile.PoseValid)
                        targetDistance = Vector3.Distance(st.Tf.position, profile.Position);
                }
            }

            // -------------------------------------------------------------------------
            // Derivations off the state ladder. v1 computed these in the brain and stored them on
            // the record; v2's brain produces them into a per-evaluation decision that is consumed
            // immediately and not persisted, so they are re-derived here from the state that IS
            // persisted, using v1's own mappings. Every place the derivation is coarser than v1's
            // is called out below.
            // -------------------------------------------------------------------------

            AIBehaviorAction action;
            TargetPriority priority;
            float aggression;

            if (fleeing)
            {
                // v1 wrote `IsStrategicRetreat ? StrategicRetreat : Flee`, and BOTH of its flee
                // branches set IsStrategicRetreat, so AIBehaviorAction.Flee was unreachable in v1.
                // Reproduced exactly rather than "corrected".
                action = AIBehaviorAction.StrategicRetreat;
            }
            else
            {
                switch (state)
                {
                    case VanillaAlertness.Suspicious:
                        // v1: `ShouldSearch ? Search : Investigate`, where ShouldSearch also
                        // required TimeSinceSeen < cfg.SearchDuration. The projection tests only
                        // "is there anywhere to search", because reading the brain's search window
                        // here would put a second copy of that rule in the compat layer, where it
                        // would drift silently the first time WP-5 retunes it.
                        action = lastKnown != Vector3.zero ? AIBehaviorAction.Search : AIBehaviorAction.Investigate;
                        break;

                    case VanillaAlertness.Alerted:
                        action = canSense ? AIBehaviorAction.Pursue : AIBehaviorAction.Search;
                        break;

                    case VanillaAlertness.Engaged:
                        action = AIBehaviorAction.Attack;
                        break;

                    default:
                        action = AIBehaviorAction.Idle;
                        break;
                }
            }

            // v1 CombatEvaluator, branch for branch. Note that its Suspicious arm carried no flee
            // test (a v1 flee required Alerted or above), so the ordering below is v1's exactly.
            if (!fleeing && state == VanillaAlertness.Engaged)
            {
                priority = TargetPriority.Immediate;
                aggression = 1f;
            }
            else if (!fleeing && state == VanillaAlertness.Alerted)
            {
                priority = TargetPriority.Confirmed;
                aggression = 0.7f;
            }
            else if (state == VanillaAlertness.Suspicious)
            {
                priority = TargetPriority.Secondary;
                aggression = 0.3f;
            }
            else
            {
                priority = TargetPriority.None;
                aggression = 0f;
            }

            // =========================================================================
            // WRITE-OUT. Field by field, in declaration order.
            // =========================================================================

            // ---- Detection -----------------------------------------------------------
            d.DetectionLevel = detection;
            d.LastKnownPosition = lastKnown;
            d.TimeSinceSeen = timeSinceSeen;

            // ---- Sensed target overrides --------------------------------------------
            // CanSense is Track's derived `CanHear || CanSee`, matching vanilla's static
            // CanSenseTarget (L4529). v1 stored it as a third independent flag and it drifted out
            // of sync with the two it was supposed to summarise.
            d.CanSense = canSense;
            d.CanSee = canSee;
            d.CanHear = canHear;

            // ---- State ---------------------------------------------------------------
            d.CurrentState = state;
            d.CurrentAction = action;

            // ---- Movement ------------------------------------------------------------
            // NO v2 EQUIVALENT, AND DELIBERATELY NOT RE-DERIVED. v1 stored the movement directive
            // the brain had just computed. In v2 the directive is produced per evaluation by
            // MovementEvaluator (WP-5) and consumed immediately by the act layer (WP-7); it is
            // never persisted on the creature. Re-deriving it here - "normalise toward
            // LastKnownPosition at 0.5 while Suspicious" - would be a second implementation of a
            // policy that is explicitly allowed to change, sitting in the one file whose entire
            // purpose is to not drift. These carry v1's no-opinion values, which are also what v1
            // itself wrote whenever the creature was Unaware or Engaged, or whenever vanilla owned
            // the movement (v1 MovementEvaluator emitted Vector3.zero in exactly those cases).
            d.DesiredDirection = Vector3.zero;
            d.DesiredSpeed = 0f;
            d.ShouldRun = false;
            d.FleeDirection = Vector3.zero;

            // ---- Group behaviour -----------------------------------------------------
            // NO v2 EQUIVALENT. v1 filled NearbyAlliesCount and IsPartOfGroup from a
            // Physics.OverlapSphere per creature, run from a coroutine precisely so it would not
            // sit on a read path. v2 deleted the coroutine layer (WP-6a) and gave the ally decision
            // to GroupEvaluator/AllyCall, neither of which keeps a census. This projection will NOT
            // run a physics query from a getter that patch bodies reach at 20 Hz per creature -
            // that is the cost v1 went out of its way to move off this path, and putting it back
            // inside a compat shim would be invisible to everyone until a profile showed it.
            // TimeUntilNextAllyCall was a countdown owned by the brain and is gone with it.
            d.NearbyAlliesCount = 0;
            d.TimeUntilNextAllyCall = 0f;
            d.IsPartOfGroup = false;

            // ---- Combat --------------------------------------------------------------
            d.TargetPriority = priority;
            d.TargetDistance = targetDistance;
            d.PlayerHealthPercent = playerHealth;
            d.SelfHealthPercent = selfHealth;

            // ---- Fleeing -------------------------------------------------------------
            // The reason is reported as StrategicRetreat rather than HealthCritical because the
            // once-per-state-entry roll that Track memoises IS the strategic-retreat roll - v1's
            // HealthCritical branch was deterministic and never rolled, so a passed roll can only
            // have come from the strategic branch. Distinguishing the two would mean copying WP-5's
            // health thresholds into this file, which is the drift this layer must not introduce.
            d.CurrentFleeReason = fleeing ? FleeReason.StrategicRetreat : FleeReason.None;

            // NO v2 EQUIVALENT. v1 snapshotted the creature's health at the instant the flee began;
            // v2 records that the roll passed, not the health it passed at. Reporting the CURRENT
            // health here would be a different fact wearing this field's name. v1's default stands.
            d.FleeStartHealth = 1f;

            // The flee roll is armed by EnterState and rolled on the first evaluation after it, so
            // the dwell time in the current state is the time spent fleeing to within one
            // evaluation - which is closer than v1's own accumulator managed across a tier change.
            d.TimeSpentFleeing = fleeing ? timeInState : 0f;

            // ---- Timing --------------------------------------------------------------
            d.TimeInCurrentState = timeInState;

            // v2 does not model "action" as a persisted thing - CurrentAction above is derived on
            // read - so there is no clock attached to one. State dwell is the closest true value:
            // the derived action changes exactly when the state does, with one exception, the
            // Alerted Pursue/Search flip that follows CanSense. v1's own field was worse than this
            // approximation: it accumulated Time.deltaTime and was never reset by anything, so it
            // measured time since the creature was first evaluated, not time in the current action.
            d.TimeInCurrentAction = timeInState;

            // NO v2 EQUIVALENT, ON PURPOSE. v1's Overmind tiered on a frame counter (evaluate every
            // 2 / 6 / 20 frames), which silently means different things at 30 fps and at 144 fps -
            // the frame-rate coupling brain survey §7 records. v2's scheduler is time-budgeted, so
            // there is no frame counter to project. LastEvalTime below carries the same information
            // in the unit v2 actually works in.
            d.FramesSinceLastEval = 0;

            // The CREATURE-level stamp, not the track's. v1's field answered "when did the brain
            // last run for this creature", and CreatureState.LastEvalTime is that same fact; the
            // per-track stamp is the eviction key and would be a different question. It is also
            // meaningful when the table is empty, which the track stamp cannot be.
            d.LastEvalTime = st.LastEvalTime;

            // ---- Debugging -----------------------------------------------------------
            // v1's GenerateDecisionReason, restricted to the branches whose inputs survive. Every
            // arm is a literal, so the whole thing is interned and this allocates nothing on a path
            // that can be read every frame - v1 built these strings inside the evaluation and
            // roughly 65% of its GC pressure was debug text nobody printed (brain survey §4.1).
            d.LastDecisionReason = DecisionReason(state, fleeing, canSee, canHear);

            // THE ALWAYS-ZERO CONFIDENCE BUG, FIXED. v1 computed a sensing confidence in
            // SensingEvaluator and then set `decision.Confidence = Clamp01(data.LastConfidence)` -
            // reading the field it was about to write - so this shipped as a permanent 0 for the
            // whole 1.x line (survey §2). v2 keeps the real value on the track for exactly this
            // projection; see Track.SensingConfidence.
            d.LastConfidence = confidence;

            // ---- Appended in v2 ------------------------------------------------------
            d.AggressionLevel = aggression;
        }

        /// <summary>
        /// v1's decision-reason strings for the branches this projection can still answer.
        ///
        /// v1's order was flee, then give-up, then the state switch. The give-up arm is missing
        /// because it tested <c>TimeSinceSeen &gt; cfg.GiveUpTime</c>, and reading the brain's
        /// give-up horizon here would put a second copy of that threshold in the compat layer.
        /// "Engaged - calling allies" is missing for the same reason as the group fields.
        /// </summary>
        private static string DecisionReason(VanillaAlertness state, bool fleeing, bool canSee, bool canHear)
        {
            if (fleeing) return "Strategic retreat";

            switch (state)
            {
                case VanillaAlertness.Unaware: return "Unaware - idle";
                case VanillaAlertness.Suspicious: return canHear ? "Suspicious - heard sound" : "Suspicious - investigating";
                case VanillaAlertness.Alerted: return canSee ? "Alerted - pursuing" : "Alerted - searching";
                case VanillaAlertness.Engaged: return "Engaged - attacking";
                default: return "Unknown state";
            }
        }

        /// <summary>
        /// Health as a 0..1 fraction, or 1 (unhurt) for anything unreadable.
        ///
        /// Vanilla's own <c>GetHealth</c> and <c>GetMaxHealth</c> dereference <c>m_nview</c>
        /// without a guard (L9325, L9384) and throw on a character whose Awake has not run, so the
        /// null test is not optional here - this is reached from a method contracted never to
        /// throw. Both are ZDO reads, so they are correct for a remote player as well as an owned
        /// creature.
        ///
        /// v1 divided without guarding either operand. The extra care is a zero/NaN guard, not a
        /// behaviour change: a NaN would sail through every consumer's threshold comparison
        /// silently, because every comparison against NaN is false.
        /// </summary>
        private static float HealthFraction(Character c)
        {
            if (c == null) return 1f;
            if (c.m_nview == null) return 1f;

            float max = c.GetMaxHealth();
            if (max <= 0f || float.IsNaN(max)) return 1f;

            float current = c.GetHealth();
            if (float.IsNaN(current)) return 1f;

            return Mathf.Clamp01(current / max);
        }

        /// <summary>
        /// The observer-side endpoint of a line-of-sight cast: vanilla's
        /// <c>m_character.m_eye.position</c> (L4582), which is the exact point
        /// <c>BaseAI.CanSeeTarget</c> casts from.
        ///
        /// Note that the observer rule is NOT the target rule - vanilla aims AT a crouching
        /// target's centre but always casts FROM the observer's eye - so this is not a missing call
        /// to <see cref="RaycastUtils.GetAimPoint"/>, which owns the target side.
        ///
        /// Vanilla dereferences the eye transform unguarded and throws for a prefab that lacks one.
        /// This runs inside a method contracted never to throw, so it degrades the way RaycastUtils
        /// documents for the target side - collider centre, then root - rather than propagating.
        /// Seeing that degradation means a creature prefab is missing its eye transform, which no
        /// vanilla prefab is.
        /// </summary>
        private static Vector3 ObserverEyePoint(Character c)
        {
            Transform eye = c.m_eye;
            if (eye != null) return eye.position;

            CapsuleCollider col = c.GetCollider();
            if (col != null) return col.bounds.center;

            return c.transform.position;
        }

        // =============================================================================
        // CACHE MAINTENANCE
        // =============================================================================

        /// <summary>
        /// The cache key: the creature's Unity instance id.
        ///
        /// SPELLED <c>GetHashCode()</c> RATHER THAN <c>GetInstanceID()</c> DELIBERATELY.
        /// <c>UnityEngine.Object.GetHashCode()</c> returns the managed <c>m_InstanceID</c> field
        /// and never touches the native side, so it is safe on a DESTROYED object - which is
        /// precisely when <see cref="Clear"/> is called. <c>GetInstanceID()</c> has been an extern
        /// native call on some Unity versions, and the whole point of keying on an int rather than
        /// on the <c>Character</c> is that a destroyed creature can still be looked up and dropped.
        /// The two return the same number for a live object, so this is a spelling choice about
        /// safety, not a different identity.
        ///
        /// Keying on the int rather than on the Character also means this cache holds no Unity
        /// references at all, so it cannot pin a destroyed wrapper the way v1's
        /// <c>Dictionary&lt;Character, AwarenessData&gt;</c> did for the whole session.
        /// </summary>
        private static int KeyOf(Character c) => c.GetHashCode();

        /// <summary>
        /// Drops rows whose creature has left the registry.
        ///
        /// Gated on <see cref="CreatureRegistry.StructuralVersion"/> so it does no work at all
        /// while nothing is registering or dropping - which is the steady state - and on
        /// <see cref="SweepMinInterval"/> so a zone load, which bumps the version dozens of times
        /// in a tick, cannot turn a per-frame read into a per-frame sweep.
        ///
        /// Nothing here is correctness-critical: an unswept row is a stale value nobody can reach,
        /// because <see cref="GetData"/> resolves through the registry and drops the row itself on
        /// the first read for an unregistered creature. This is reclaim, and reclaim only.
        ///
        /// Allocation-free after warm-up: the two scratch collections are reused, and the foreach
        /// over the dictionary uses its concrete struct enumerator rather than boxing an interface.
        /// </summary>
        private static void SweepIfRegistryChanged(float now)
        {
            if (_rows.Count == 0) return;

            int version = CreatureRegistry.StructuralVersion;
            if (version == _sweptVersion) return;
            if (now - _lastSweepTime < SweepMinInterval) return;

            _sweptVersion = version;
            _lastSweepTime = now;

            try
            {
                _liveIds.Clear();
                int count = CreatureRegistry.Count;
                for (int i = 0; i < count; i++)
                {
                    CreatureState st = CreatureRegistry.At(i);
                    if (st == null) continue;

                    Character c = st.Creature;

                    // ReferenceEquals, not the Unity operator: a destroyed creature that is still
                    // in the registry (it is dropped on the next validation lap, not instantly)
                    // must keep its row alive, or every read in the meantime would allocate a fresh
                    // record and immediately throw it away.
                    if (!ReferenceEquals(c, null)) _liveIds.Add(KeyOf(c));
                }

                _deadIds.Clear();
                foreach (KeyValuePair<int, Row> entry in _rows)
                {
                    if (!_liveIds.Contains(entry.Key)) _deadIds.Add(entry.Key);
                }

                for (int i = 0; i < _deadIds.Count; i++) _rows.Remove(_deadIds[i]);
            }
            catch (Exception ex)
            {
                ReportOnce("AwarenessSystem.Sweep", ex);
            }
            finally
            {
                _deadIds.Clear();
                _liveIds.Clear();
            }
        }

        // One error line per site, then silence for the session. Every method in this file can be
        // called from a foreign patch body at frame cadence, so an unthrottled log from here would
        // be tens of thousands of lines a minute and would bury the one stack trace that could be
        // acted on. Runtime.Guard is not used because these bodies need locals and return values,
        // and a closure per call is a heap allocation on a per-frame path.
        private static readonly HashSet<string> _reported = new HashSet<string>();

        private static void ReportOnce(string site, Exception ex)
        {
            if (!_reported.Add(site)) return;

            ShadowsOfMidgard.Log?.LogError(
                $"[SoM/Compat] {site} threw and answered with the vanilla floor (further occurrences " +
                $"suppressed). The frozen v1 AwarenessData surface may be reporting defaults to other " +
                $"mods: {ex}");
        }
    }
}
