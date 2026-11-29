using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// One creature's memory of ONE player. This type is the whole point of the v2 overhaul.
    ///
    /// WHY THIS EXISTS. v1 kept a single <c>AwarenessData</c> per creature, computed against
    /// <c>Player.m_localPlayer</c> and nothing else. Every sensing patch then answered the same
    /// value no matter which <c>Character</c> vanilla was asking about, so in multiplayer a
    /// creature either saw everybody or nobody depending on how well the local player happened to
    /// be hidden. Perception is a relation between an observer and a target; it needs a record
    /// per pair, and this is it.
    ///
    /// WHY A MUTABLE STRUCT AND NOT A CLASS. At the design ceiling - 200 creatures x 10 tracked
    /// players - there are 2000 live records, and the scheduler rewrites most of their fields on
    /// every evaluation. As a class that is 2000 heap objects with 2000 more pointers for the GC
    /// to chase every collection, permanently, for data that is never shared and never outlives
    /// its table. As a struct in a flat array it is one allocation per creature, contiguous, and
    /// the evaluators mutate it in place through <c>ref</c>.
    ///
    /// CONSEQUENCE OF THAT CHOICE: never copy a Track by value if you intend to write to it.
    /// <c>var t = table.At(i)</c> silently gives you a copy and your writes vanish.
    /// The only correct form is <c>ref Track t = ref table.At(i)</c>.
    ///
    /// WHY <see cref="PlayerId"/> IS A <c>long</c> AND NOT A <c>ZDOID</c>. Verified facts §1.6:
    /// <c>Game.SpawnPlayer</c> instantiates a *fresh* Player prefab on every respawn and calls
    /// <c>ZNet.SetCharacterID</c> with the new object's ZDOID, so a player's ZDOID changes every
    /// time they die. A ZDOID-keyed track therefore orphans on death - the creature forgets who
    /// it was hunting the instant it kills them, and a second, empty track is created for the
    /// same human being. <c>Player.GetPlayerID()</c> (facts §3) reads a <c>long</c> straight off
    /// the ZDO, is generated once per character profile, is re-applied by <c>SpawnPlayer</c>, and
    /// resolves for a remote player with no loaded <c>Player</c> instance. It is stable across
    /// death, zone unload and ownership handover. It is also the only player identity permitted
    /// on the wire (cross-cutting rule 4) - see TrackDigest.
    /// </summary>
    public struct Track
    {
        // -----------------------------------------------------------------------------
        // IDENTITY
        // -----------------------------------------------------------------------------

        /// <summary>
        /// The tracked player's <c>Player.GetPlayerID()</c>. Never a ZDOID (see the type remarks).
        /// Zero is not a valid id - <c>GetPlayerID()</c> returns 0 when the ZNetView is invalid -
        /// and <see cref="TrackTable"/> refuses to create a track for it, because a zero-keyed
        /// track would be shared by every player whose character had not finished spawning.
        /// </summary>
        public long PlayerId;

        // -----------------------------------------------------------------------------
        // DETECTION AND STATE
        // -----------------------------------------------------------------------------

        /// <summary>
        /// Accumulated detection of this player by this creature, 0..1. The evaluators integrate
        /// it (<c>Detection + gain * dt</c>) and it is the input to the state ladder.
        /// Left as a bare field rather than a clamping property so the ported v1 evaluators can
        /// keep their exact <c>Mathf.Clamp01(...)</c> expressions - clamping in two places is how
        /// a formula quietly stops matching the one it was ported from.
        /// </summary>
        public float Detection;

        /// <summary>
        /// The hysteresis ladder's current rung for this player. Write it ONLY through
        /// <see cref="EnterState"/>; assigning the field directly leaves
        /// <see cref="TimeInCurrentState"/> and the flee-roll memo stale.
        /// </summary>
        public VanillaAlertness State;

        /// <summary>
        /// Seconds spent at the current <see cref="State"/>. Reset by <see cref="EnterState"/>.
        /// v1 wrote this per creature and never read it; per player it is what lets a state be
        /// held for a minimum dwell time instead of chattering across a threshold.
        /// </summary>
        public float TimeInCurrentState;

        // -----------------------------------------------------------------------------
        // SENSING RESULT - what the three sense patches answer from
        // -----------------------------------------------------------------------------

        /// <summary>Last computed "this creature can see that player". Read by the CanSeeTarget prefix.</summary>
        public bool CanSee;

        /// <summary>Last computed "this creature can hear that player". Read by the CanHearTarget prefix.</summary>
        public bool CanHear;

        /// <summary>
        /// Result of the most recent line-of-sight cast, INCLUDING the mist gate (cross-cutting
        /// rule 2 - <c>ParticleMist.IsMistBlocked</c> may only ever contribute "blocked").
        ///
        /// This is stored separately from <see cref="CanSee"/> because the two decay differently:
        /// LOS is an expensive physics fact that is resampled on a period, while CanSee is a cheap
        /// derivation recomputed every evaluation from LOS plus visibility, distance and cone.
        ///
        /// It is NOT permission to skip the cast once the track is Alerted. Facts §2.5: vanilla's
        /// <c>alerted</c> flag gates only the FOV cone at L4608; the view-block raycast at L4614 is
        /// unconditional. Skipping it latches the creature into seeing through walls forever,
        /// because a stale "true" keeps detection pinned, which keeps the state Alerted, which
        /// keeps the cast skipped. Alerted tracks get a LONGER <see cref="LastLosCheckTime"/>
        /// period, never no cast at all.
        /// </summary>
        public bool HadLos;

        /// <summary>
        /// <c>Time.time</c> of the last LOS cast for this pair. The recheck period is applied
        /// against this, per player - a creature chasing A must not have its LOS to B refreshed
        /// as a side effect of looking at A.
        /// </summary>
        public float LastLosCheckTime;

        /// <summary>
        /// How much the sensing model trusts its own answer, 0..1. Kept because it is projected
        /// into the frozen <c>AwarenessData</c> surface that sibling mods read; v1 computed it in
        /// SensingEvaluator and then dropped it on the floor (survey §2, the always-zero
        /// <c>Confidence</c> bug). Preserving it here is what fixes that.
        /// </summary>
        public float SensingConfidence;

        // -----------------------------------------------------------------------------
        // MEMORY OF THE TARGET
        // -----------------------------------------------------------------------------

        /// <summary>
        /// Where this player was last actually sensed. The search/investigate movement code
        /// steers at this. Meaningless until <see cref="HasEverSeen"/> is true - it is
        /// <c>Vector3.zero</c> on a fresh track, and world origin is a real, reachable place.
        /// </summary>
        public Vector3 LastKnownPosition;

        /// <summary>
        /// Seconds since this player was last sensed, integrated by the sensing pass. This is the
        /// v1 field the give-up and search timers compare against, kept in v1's units for
        /// evaluator parity.
        ///
        /// It starts at <see cref="NeverSeen"/>, not at 0. Cross-cutting rule 8: the failure floor
        /// is vanilla and no default may produce MORE perception than vanilla. Zero means "seen
        /// this instant", so a brand-new track defaulting to zero would hand every creature one
        /// evaluation's worth of free knowledge about a player it has never sensed.
        /// </summary>
        public float TimeSinceSeen;

        /// <summary>
        /// Absolute <c>Time.time</c> of the last sighting/hearing, or 0 if never.
        /// Kept alongside <see cref="TimeSinceSeen"/> because the two answer different questions:
        /// TimeSinceSeen is an accumulator that only advances while the pair is being evaluated
        /// (so it is correct for the evaluators' dt-integrated logic), whereas this is wall-clock
        /// and stays correct across a scheduling gap, a tier change or an ownership handover.
        /// Anything comparing against real elapsed time must use this one.
        /// </summary>
        public float LastSeenTime;

        // -----------------------------------------------------------------------------
        // SCHEDULING
        // -----------------------------------------------------------------------------

        /// <summary>
        /// <c>Time.time</c> of the last evaluation of this pair. Two jobs: it is the scheduler's
        /// dt source, and it is <see cref="TrackTable"/>'s eviction and prune key. Never key a
        /// cache on <c>ZDO.DataRevision</c> instead (cross-cutting rule 5, facts §1.7) - it churns
        /// on every position change for any moving owned creature.
        /// </summary>
        public float LastEvalTime;

        // -----------------------------------------------------------------------------
        // FLEE ROLL - the rate-correction memo (plan WP-5)
        // -----------------------------------------------------------------------------

        /// <summary>
        /// True once the flee check has been rolled for the current <see cref="State"/> entry.
        /// Cleared by <see cref="EnterState"/>.
        ///
        /// WHY THIS FIELD EXISTS. v1 re-rolled <c>Lerp(0.7, 0, health) &gt; Random.value</c> on
        /// every evaluation, so the real per-second flee probability was a function of how often
        /// the creature happened to be evaluated. Any tiered scheduler - including v2's - changes
        /// the evaluation rate by distance, which would silently make distant creatures braver
        /// than near ones for reasons that have nothing to do with the design. The two sanctioned
        /// fixes are to roll against <c>1 - Pow(1 - p, dt)</c> every evaluation, or to roll exactly
        /// once per state entry and remember the answer. This pair of fields implements the second.
        /// </summary>
        public bool FleeRolled;

        /// <summary>
        /// The remembered outcome of that roll. Without it "already rolled" is useless: the flee
        /// directive is rebuilt from scratch on every evaluation, so a creature that rolled true
        /// once and then stopped rolling would immediately stop fleeing on the next pass.
        /// </summary>
        public bool FleeRollPassed;

        /// <summary>
        /// 2.1.0: this track was raised by an ally's call (AllyCall.SeedTrack), not by this creature's own
        /// senses. A told creature goes and looks, but does not call for help itself, so one shout cannot
        /// relay 30 m at a time across a whole village. Cleared the moment it senses the player itself
        /// (Perception), and by <see cref="Reset"/>. Local to the owning peer; not replicated.
        /// </summary>
        public bool Told;

        // -----------------------------------------------------------------------------
        // DERIVED - properties, not fields; they cost nothing to store
        // -----------------------------------------------------------------------------

        /// <summary>
        /// Vanilla's static <c>CanSenseTarget</c> (L4529) is exactly "hear OR see", so this is
        /// derived rather than stored. v1 stored it as a third flag and it drifted out of sync
        /// with the two it was supposed to summarise.
        /// </summary>
        public bool CanSense => CanHear || CanSee;

        /// <summary>
        /// Whether <see cref="LastKnownPosition"/> means anything. Anything steering at the last
        /// known position must gate on this, or a never-sensed track sends the creature to (0,0,0).
        /// </summary>
        public bool HasEverSeen => LastSeenTime > 0f;

        /// <summary>
        /// The "never seen" seeding value for <see cref="TimeSinceSeen"/>. Finite and only an hour
        /// so that the sensing pass's <c>TimeSinceSeen += dt</c> can never reach infinity or NaN,
        /// while still tripping every give-up and search-expiry comparison on the first look.
        /// </summary>
        public const float NeverSeen = 3600f;

        // -----------------------------------------------------------------------------
        // MUTATORS
        // -----------------------------------------------------------------------------

        /// <summary>
        /// Puts this slot into the pristine state for <paramref name="playerId"/>.
        ///
        /// Slots are recycled - a struct array never nulls anything out - so every field must be
        /// written here, including the ones that "obviously" default to zero. A field forgotten
        /// here is a field the previous occupant of the slot silently donates to the next player,
        /// and the failure looks like a stranger inheriting someone else's detection level.
        ///
        /// Every value is chosen at the vanilla floor (rule 8): invisible, inaudible, no LOS,
        /// unaware, never seen.
        /// </summary>
        public void Reset(long playerId, float now)
        {
            PlayerId = playerId;

            Detection = 0f;
            State = VanillaAlertness.Unaware;
            TimeInCurrentState = 0f;

            CanSee = false;
            CanHear = false;
            HadLos = false;
            LastLosCheckTime = 0f;
            SensingConfidence = 0f;

            LastKnownPosition = Vector3.zero;
            TimeSinceSeen = NeverSeen;
            LastSeenTime = 0f;

            // Seeded to "now", not to 0. LastEvalTime is the staleness key TrackTable evicts on,
            // and a track created with LastEvalTime = 0 is the stalest thing in the table, so the
            // player who just walked into range would be the first one thrown out again.
            LastEvalTime = now;

            FleeRolled = false;
            FleeRollPassed = false;
            Told = false;
        }

        /// <summary>
        /// The only sanctioned way to change <see cref="State"/>. Moving a rung on the ladder has
        /// two invariants attached to it - the dwell timer restarts and the once-per-entry flee
        /// roll is re-armed - and a direct field assignment honours neither. Re-entering the state
        /// already held is a no-op, so an evaluator that calls this unconditionally with its
        /// computed state does not keep resetting the dwell timer to zero.
        /// </summary>
        public void EnterState(VanillaAlertness next)
        {
            if (next == State) return;

            State = next;
            TimeInCurrentState = 0f;
            FleeRolled = false;
            FleeRollPassed = false;
        }
    }
}
