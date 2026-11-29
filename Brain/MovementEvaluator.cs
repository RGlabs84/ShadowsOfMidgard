using UnityEngine;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // MOVEMENT - AND, MOSTLY, THE DELIBERATE ABSENCE OF IT
    // =====================================================================================
    //
    // READ THIS BEFORE "FIXING" THE EMPTY BRANCHES. Three of this evaluator's five outcomes emit
    // Vector3.zero / speed 0 / MovementStrategy.None. They look like unfinished code. They are the
    // most load-bearing lines in the file.
    //
    // A zero Direction is not "stand still" - it is the act layer's agreed value for "SoM has no
    // opinion here, leave vanilla's movement alone" (v1 BehaviorSystem.ApplyMovement:304-310 returns
    // early on it precisely so that SetMoveDir(zero) is never called, which WOULD freeze the
    // creature). SoM emits it whenever vanilla is already doing the right thing:
    //
    //   * ALERTED WITH A SENSED TARGET, and ENGAGED. Vanilla has a real m_targetCreature here and
    //     pathfinds to it, closes to its own weapon range and runs the per-creature attack approach.
    //     Emitting a direction would let the act layer stomp that pathfinder with a beeline - the
    //     creature would walk into the wall it was routing around. This is v1's comment, kept
    //     verbatim below because it has already been "fixed" once.
    //   * UNAWARE. Nothing has been sensed; there is nothing to steer at.
    //
    // SoM only steers in the one case vanilla genuinely cannot handle: the creature has lost the
    // target, so vanilla has no m_targetCreature and therefore no destination, but SoM still
    // remembers where the player was. That is the search, and it is the whole reason this file
    // exists.
    //
    // -------------------------------------------------------------------------------------
    // WHAT CHANGED FROM v1, AND WHY - the complete list.
    // -------------------------------------------------------------------------------------
    //
    //  1. INPUTS. v1 read one AwarenessData per creature, computed against Player.m_localPlayer.
    //     v2 reads the Track for the pair being evaluated. The arithmetic is untouched.
    //
    //  2. THE SEARCH GATE IS Track.HasEverSeen, NOT `LastKnownPosition != Vector3.zero`.
    //     v1's test was a stand-in for "have we ever actually sensed this player": a fresh record
    //     zeroes the position, so zero meant unset. It is wrong at world origin, which is a real
    //     and reachable place, and v2 states the intended question directly - see the remarks on
    //     StealthDecision.SearchTarget and Track.HasEverSeen, which require this gate by name.
    //     The two answers differ for exactly one input: a player sensed while standing on (0,0,0),
    //     whom v1 refused to search for.
    //
    //  3. NO WRITE-BACK OF THE DIRECTIVE. v1 mirrored Direction/Speed/ShouldRun onto AwarenessData.
    //     v2 does not persist the movement directive at all - it is produced here and consumed
    //     immediately by the act layer - and Compat/LegacyAwareness.cs:684-696 documents the frozen
    //     v1 fields as permanently reporting the no-opinion values for that reason. Writing them
    //     here would put a second, disagreeing source of truth behind a field that file promises
    //     never to derive.
    //
    //  4. THE GIVE-UP HORIZON GOES THROUGH Directives.GiveUpTime(cfg.GiveUpTime), so a per-creature
    //     AIProfile can move it. The SEARCH WINDOW deliberately does not - see the comment at the
    //     call site.
    //
    // THREADING. Main thread only; reads a Unity transform.
    // ALLOCATION. None. Every value written is a struct field or a Vector3.
    // =====================================================================================

    /// <summary>
    /// Phase 6 of the brain: what, if anything, SoM wants this creature to do with its feet about
    /// this player. Ported from v1 <c>Systems/StealthBrain/MovementEvaluator.cs</c>.
    /// </summary>
    public static class MovementEvaluator
    {
        /// <summary>
        /// Radius the act layer treats as "arrived" for a SUSPICIOUS investigation. Small, because
        /// a suspicious creature is following a vague impression and should end up roughly where the
        /// noise came from rather than precisely on it.
        /// </summary>
        public const float SuspiciousSearchRadius = 10f;

        /// <summary>
        /// Radius for an ALERTED search. Wider than the suspicious one on purpose: an alerted
        /// creature that lost sight is sweeping a larger area at speed, and a tight radius makes it
        /// stop dead the instant it reaches a coordinate the player has long since left.
        /// </summary>
        public const float AlertedSearchRadius = 15f;

        /// <summary>
        /// Speed emitted for an alerted search. Full chase speed - the creature is not being
        /// cautious, it is hunting - and it is the ALERTED number, distinct from the suspicious
        /// pace, which is configurable. v1 hardcoded both; only the suspicious one has a config
        /// binding to honour.
        /// </summary>
        public const float AlertedSearchSpeed = 1f;

        // Below this the direction carries no usable heading and normalising it would produce a
        // NaN vector, which propagates silently through every downstream comparison.
        private const float DirectionEpsilon = 1e-4f;

        /// <summary>
        /// Fills <paramref name="decision"/>'s movement directive, search target and the two
        /// search/give-up flags for one (creature, player) pair.
        ///
        /// Run AFTER the sensing pass and the state ladder - it reads <c>trk.State</c> and
        /// <c>trk.CanSense</c>, which those two own - and AFTER the flee evaluator, because the flee
        /// branch outranks every state branch and reads <c>decision.Flee</c>.
        ///
        /// <paramref name="p"/> is unused by the arithmetic. It is in the signature so that all
        /// five evaluators take the same (creature, player, directives, track) tuple and the brain
        /// can call them in a straight line without reshaping its arguments per phase.
        /// </summary>
        public static void EvaluateMovement(CreatureState cs, in PlayerProfile p, in Directives dir,
                                            ref Track trk, StealthConfigModel cfg,
                                            StealthDecision decision)
        {
            if (decision == null) return;

            // v1 opened with `decision.Movement = new MovementDirective()`. Kept, even though the
            // brain resets the whole decision before the pass: this evaluator must produce the same
            // answer whether or not its caller remembered to, and the four fields it does not write
            // in every branch (Speed, ShouldRun, Strategy) are exactly the ones a stale directive
            // would donate to the next player.
            decision.Movement = default(MovementDirective);

            // Unity's overloaded == catches a destroyed creature as well as a null reference. An
            // all-default directive is the correct answer for one that has gone: no opinion, vanilla
            // keeps its movement.
            if (cs == null || !cs.Alive) return;

            // The config is pushed into a POCO once per SettingChanged, so every read below is a
            // field load, not a ConfigEntry read. Falling back to the live snapshot rather than to
            // hardcoded numbers keeps one source for the three values this file reads; SOMConfig.Active
            // is a static readonly instance created at type load and is never null or replaced, so
            // there is no second rung to fall to and none is invented here.
            if (cfg == null) cfg = SOMConfig.Active;

            Vector3 aiPos = cs.Tf.position;

            // The persistent per-pair rung, not decision.State. Both carry the same value once the
            // state evaluator has run, but Track is the thing that survives the evaluation and
            // Track.EnterState is the only writer, so it cannot disagree with the dwell timer.
            VanillaAlertness state = trk.State;

            // Meaningless until the pair has genuinely been sensed once - see the file header,
            // point 2. Computed once because both the movement branches and the ShouldSearch flag
            // below ask the same question and must not be able to answer it differently.
            bool haveMemory = trk.HasEverSeen;
            bool searchWindowOpen = haveMemory && trk.TimeSinceSeen < cfg.SearchDuration;

            if (decision.Flee.ShouldFlee)
            {
                // v1 read data.FleeDirection, which its FleeEvaluator wrote alongside
                // decision.Flee.FleeTarget on the same pass (v1 FleeEvaluator.cs:57-59). v2 does not
                // persist a flee direction anywhere and does not want a second copy of the geometry:
                // FleeTarget IS `aiPos + awayDir * STRATEGIC_RETREAT_DISTANCE`, computed this same
                // evaluation from this same position, so normalising it back recovers awayDir
                // exactly and leaves the flee evaluator the only code that decides which way "away"
                // is.
                Vector3 away = decision.Flee.FleeTarget - aiPos;
                float awayLen = away.magnitude;

                // Degenerate only if the flee target was never written, or if the player is standing
                // exactly on the creature - in which case there is no "away" to compute and the
                // no-opinion value is the honest answer. It leaves vanilla driving rather than
                // freezing the creature mid-flee, which is what a zeroed SetMoveDir would do.
                decision.Movement.Direction = awayLen > DirectionEpsilon ? away / awayLen : Vector3.zero;
                decision.Movement.Speed = 1f;
                decision.Movement.ShouldRun = true;
                decision.Movement.Strategy = MovementStrategy.AwayFromPlayer;
            }
            else
            {
                switch (state)
                {
                    case VanillaAlertness.Unaware:
                        // Nothing sensed, nothing to steer at. Vanilla's idle/patrol behaviour owns
                        // the creature completely.
                        decision.Movement.Direction = Vector3.zero;
                        decision.Movement.Speed = 0f;
                        decision.Movement.ShouldRun = false;
                        decision.Movement.Strategy = MovementStrategy.None;
                        break;

                    case VanillaAlertness.Suspicious:
                        if (searchWindowOpen)
                        {
                            Vector3 searchDir = (trk.LastKnownPosition - aiPos).normalized;
                            decision.Movement.Direction = searchDir;

                            // v1 hardcoded 0.5f here. cfg.SearchSpeedFactor holds exactly that
                            // default and IS the search pace v1 shipped - v1 applied it in
                            // Patches/BaseAI_SetMoveDir_Patch.cs:38, which throttles
                            // Character.SetMoveDir for any creature whose action is Search or
                            // Investigate, so the knob worked; it simply never reached this file.
                            //
                            // THE ONE HAZARD THIS CREATES, FOR WHOEVER WRITES THE ACT LAYER: the
                            // factor must be applied in exactly ONE of the two places. In v1 the two
                            // consumers were disjoint by construction - the search path went through
                            // BehaviorSystem.MoveToPathed, which passes run:true and ignores
                            // Movement.Speed entirely, while the only consumer that did multiply by
                            // Movement.Speed was the FLEE branch, which is not Search/Investigate and
                            // so was never touched by the patch. Keep that disjointness. If the act
                            // layer both ports the SetMoveDir throttle and multiplies by this Speed,
                            // a non-default configuration compounds to factor squared, which is
                            // invisible at the default because 0.5 is also what v1 hardcoded.
                            decision.Movement.Speed = cfg.SearchSpeedFactor;

                            decision.Movement.ShouldRun = false;
                            decision.Movement.Strategy = MovementStrategy.TowardLastSeen;
                            decision.SearchTarget = trk.LastKnownPosition;
                            decision.SearchRadius = SuspiciousSearchRadius;
                        }
                        else
                        {
                            decision.Movement.Direction = Vector3.zero;
                            decision.Movement.Speed = 0f;
                            decision.Movement.ShouldRun = false;
                            decision.Movement.Strategy = MovementStrategy.None;
                        }
                        break;

                    case VanillaAlertness.Alerted:
                        if (trk.CanSense)
                        {
                            // Vanilla owns pursuit: it has a real target here and will
                            // pathfind to it. Emitting a direction would only let
                            // BehaviorSystem stomp the pathfinder with a beeline.
                            decision.Movement.Direction = Vector3.zero;
                            decision.Movement.Speed = 0f;
                            decision.Movement.ShouldRun = false;
                            decision.Movement.Strategy = MovementStrategy.None;
                        }
                        else if (searchWindowOpen)
                        {
                            Vector3 searchDir = (trk.LastKnownPosition - aiPos).normalized;
                            decision.Movement.Direction = searchDir;
                            decision.Movement.Speed = AlertedSearchSpeed;
                            decision.Movement.ShouldRun = true;
                            decision.Movement.Strategy = MovementStrategy.TowardLastSeen;
                            decision.SearchTarget = trk.LastKnownPosition;
                            decision.SearchRadius = AlertedSearchRadius;
                        }
                        else
                        {
                            decision.Movement.Direction = Vector3.zero;
                            decision.Movement.Speed = 0f;
                            decision.Movement.ShouldRun = false;
                            decision.Movement.Strategy = MovementStrategy.None;
                        }
                        break;

                    case VanillaAlertness.Engaged:
                        // Vanilla owns all movement while engaged. It pathfinds to
                        // m_targetCreature, closes to its own weapon range and handles
                        // the attack approach per creature.
                        decision.Movement.Direction = Vector3.zero;
                        decision.Movement.Speed = 0f;
                        decision.Movement.ShouldRun = false;
                        decision.Movement.Strategy = MovementStrategy.None;
                        break;
                }
            }

            // Deliberately NOT gated on the flee branch, and deliberately not narrowed to the two
            // branches that actually set a SearchTarget - this is v1's condition unchanged. It reads
            // true for an alerted creature that can currently see the player, which is harmless
            // because SearchTarget is null there and the act layer gates its search movement on
            // SearchTarget.HasValue, and because DetermineAction resolves that case to Pursue before
            // it ever consults this flag.
            decision.ShouldSearch = (state == VanillaAlertness.Suspicious ||
                                     state == VanillaAlertness.Alerted) &&
                                    searchWindowOpen;

            // THE SEARCH WINDOW (cfg.SearchDuration, above) IS NOT SCALED BY THE PROFILE AND THE
            // GIVE-UP HORIZON IS. They are different quantities: the window is how long the creature
            // bothers walking to a remembered coordinate, the horizon is how long it remembers at
            // all, and only the second is what AIProfile.GiveUpTimeMul is documented to move
            // (Directives.GiveUpTime). Scaling both off one multiplier would silently make
            // "remembers longer" also mean "walks further", which no consumer asked for.
            //
            // Strict `>`, as in v1: at exactly the horizon the creature has not yet given up.
            decision.ShouldGiveUp = trk.TimeSinceSeen > dir.GiveUpTime(cfg.GiveUpTime);

            decision.Debug.SuggestedDirection = decision.Movement.Direction;
            decision.Debug.SuggestedSpeed = decision.Movement.Speed;
            decision.Debug.Strategy = decision.Movement.Strategy;
        }
    }
}
