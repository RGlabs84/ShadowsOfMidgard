namespace ShadowsOfMidgard
{
    /// <summary>
    /// =====================================================================================
    /// THE ALERTNESS LADDER. One track's detection level in, one rung out.
    /// =====================================================================================
    ///
    /// Ported from v1 <c>Systems/StealthBrain/StateEvaluator.cs</c> comparison for comparison.
    /// The only things that changed are its inputs - v1 read and wrote one
    /// <c>AwarenessData</c> per CREATURE, computed against <c>Player.m_localPlayer</c> and
    /// nobody else, which is the defect the whole v2 overhaul exists to fix. This version reads
    /// and writes one <see cref="Track"/> per (creature, player) PAIR. The arithmetic is
    /// untouched.
    ///
    /// -------------------------------------------------------------------------------------
    /// THE ASYMMETRY IS THE POINT. DO NOT TIDY IT INTO MATCHING THRESHOLDS.
    /// -------------------------------------------------------------------------------------
    /// A rung is entered at its own threshold and left at a FRACTION of it -
    /// <see cref="EngagedDropFactor"/> (0.7) of the Alerted threshold to fall out of Engaged,
    /// <see cref="AlertedDropFactor"/> (0.5) of the Suspicious threshold to fall out of Alerted,
    /// and the bare <see cref="UnawareFloor"/> (0.02) to fall out of Suspicious. That gap is
    /// deliberate hysteresis, and it is load-bearing rather than an accident of tuning:
    /// detection is integrated continuously (<c>Detection + gain * dt</c>) and therefore spends
    /// real time sitting near whichever threshold it just crossed. With a single symmetric
    /// threshold per rung, one evaluation's worth of gain puts the track over and the next
    /// evaluation's worth of decay puts it back under, at up to 20 Hz - and every consumer of
    /// the rung chatters with it: <c>Track.TimeInCurrentState</c> never accumulates, the
    /// once-per-entry flee roll re-arms constantly (see <see cref="Track.EnterState"/>), WP-7's
    /// alert driver flips vanilla's <c>Alert()</c> on and off, and the replication gate in
    /// WP-8 publishes a digest on every flip because a state change bypasses its
    /// detection-delta test. The asymmetric constants are what make that impossible, so
    /// "cleaning them up" would reintroduce five separate symptoms in five separate files.
    ///
    /// -------------------------------------------------------------------------------------
    /// THE THREE FALLING RULES CASCADE WITHIN ONE EVALUATION. That is v1's behaviour and it is
    /// preserved verbatim: they are three independent <c>if</c>s over one working value, not an
    /// <c>if/else</c> chain, so a track whose detection has collapsed to zero walks
    /// Engaged -> Alerted -> Suspicious -> Unaware in a single call. It matters most for a
    /// creature on the scheduler's far tier, whose <c>dt</c> is large enough that detection can
    /// cross every floor between two evaluations; a one-rung-per-evaluation ladder would make
    /// such a creature take three evaluations - seconds - to forget a player it can no longer
    /// sense, purely because it is far away. Reproduced, not "fixed".
    /// -------------------------------------------------------------------------------------
    ///
    /// THREADING. Main thread only, like everything the scheduler drives. Nothing here touches
    /// Unity, but <see cref="Perception.ApplyForceAlert"/> does not promise that forever.
    /// </summary>
    public static class StateEvaluator
    {
        /// <summary>
        /// Fraction of <c>AlertedThreshold</c> that detection must fall below for an Engaged
        /// track to drop to Alerted. See the type remarks for why it is not 1.0.
        /// </summary>
        public const float EngagedDropFactor = 0.7f;

        /// <summary>
        /// Fraction of <c>SuspiciousThreshold</c> that detection must fall below for an Alerted
        /// track to drop to Suspicious.
        /// </summary>
        public const float AlertedDropFactor = 0.5f;

        /// <summary>
        /// The absolute detection floor below which a Suspicious track goes Unaware.
        ///
        /// A BARE CONSTANT, NOT A FRACTION OF <c>SuspiciousThreshold</c>, AND THAT IS v1's
        /// SHAPE. The bottom rung has nothing below it to be pushed back up from, so the exit
        /// only has to be low enough that ordinary decay reaches it promptly; expressing it as a
        /// fraction would make the time-to-forget move whenever somebody retuned the Suspicious
        /// threshold, which is a knob about how easily a creature gets curious, not about how
        /// long it stays that way.
        /// </summary>
        public const float UnawareFloor = 0.02f;

        /// <summary>
        /// Advances <paramref name="trk"/> one step up or down the ladder from its own
        /// <see cref="Track.Detection"/>, ages the dwell timer, re-applies the
        /// <c>SoM_ForceAlert</c> floor and publishes the result onto
        /// <paramref name="decision"/>. Returns the rung the track ended on.
        ///
        /// <paramref name="dt"/> is seconds since THIS PAIR was last evaluated, not since the
        /// last frame. The scheduler tiers by distance, so for a far-tier creature the two
        /// differ by an order of magnitude and <see cref="Track.TimeInCurrentState"/> - which
        /// is what any minimum-dwell rule and the compat layer's <c>TimeSpentFleeing</c>
        /// projection read - would run at the wrong rate on exactly the creatures that are
        /// cheapest to get wrong.
        ///
        /// <paramref name="decision"/> may be null. The ladder is the one part of the brain the
        /// parity harness (plan WP-5 acceptance) replays on its own, driving a bare
        /// <c>(detection, dt)</c> sequence through a <see cref="Track"/> with no decision in
        /// hand; requiring one would mean the harness tested a different code path than the game.
        ///
        /// <paramref name="cs"/> and <paramref name="p"/> are unused by the arithmetic - the rung
        /// depends on nothing but this pair's own detection level. They are in the signature so
        /// that every evaluator takes the same (creature, player, directives, track, config,
        /// decision) tuple and the brain can call the phases in a straight line without reshaping
        /// its arguments between them.
        /// </summary>
        public static VanillaAlertness EvaluateStateTransitions(CreatureState cs, in PlayerProfile p,
                                                                in Directives dir, ref Track trk,
                                                                StealthConfigModel cfg,
                                                                StealthDecision decision, float dt)
        {
            // A negative or NaN dt would run the dwell timer backwards or poison it permanently -
            // every comparison against NaN is false, so a NaN TimeInCurrentState never satisfies
            // a minimum-dwell test again and nothing logs why. Same guard, same reasoning and the
            // same clamp direction as Perception.Evaluate, which sees the identical dt.
            if (float.IsNaN(dt) || dt < 0f) dt = 0f;

            // The config is pushed into a POCO once per SettingChanged, so a caller that hoisted it
            // hands over a field, not a ConfigEntry read. Falling back to the live snapshot rather
            // than to hardcoded numbers keeps one source for the three thresholds below - a second
            // set of literals here is how a retuned ladder silently stops matching itself.
            if (cfg == null) cfg = SOMConfig.Active;
            if (cfg == null) return trk.State;

            // Detection cannot be NaN here: the sensing pass integrates it through
            // SensingMath.Clamp01, which collapses every non-finite value to 0 precisely so this
            // ladder cannot latch. Worth knowing before adding a fourth rung - every comparison
            // below is false against NaN, so a poisoned track would freeze on whatever rung it
            // held and decay would never reach it.
            float det = trk.Detection;

            // The ladder runs on a LOCAL, never on trk.State directly. Track.State may only be
            // written through EnterState (it is the sole thing that zeroes the dwell timer and
            // re-arms the flee roll), and a ladder that mutated the field in place would have
            // performed up to four transitions' worth of side effects to reach one answer.
            VanillaAlertness next = trk.State;

            // -----------------------------------------------------------------------------
            // RISING - v1 lines 13-24
            // -----------------------------------------------------------------------------
            // Engaged is an assignment and the other two are floors ("at least"), which is not a
            // sloppy copy of the same idea three times: crossing the Engaged threshold pulls a
            // track UP from anywhere, while the lower two must never pull an already-higher track
            // DOWN - that is the falling block's job, and only it applies the hysteresis factors.
            if (det >= cfg.EngagedThreshold)
            {
                next = VanillaAlertness.Engaged;
            }
            else if (det >= cfg.AlertedThreshold)
            {
                if (next < VanillaAlertness.Alerted) next = VanillaAlertness.Alerted;
            }
            else if (det >= cfg.SuspiciousThreshold)
            {
                if (next < VanillaAlertness.Suspicious) next = VanillaAlertness.Suspicious;
            }

            // -----------------------------------------------------------------------------
            // FALLING - v1 lines 26-33. Three independent ifs, deliberately cascading.
            // -----------------------------------------------------------------------------
            if (next == VanillaAlertness.Engaged && det < cfg.AlertedThreshold * EngagedDropFactor)
                next = VanillaAlertness.Alerted;

            if (next == VanillaAlertness.Alerted && det < cfg.SuspiciousThreshold * AlertedDropFactor)
                next = VanillaAlertness.Suspicious;

            // THE SEARCH WINDOW HOLDS SUSPICIOUS (2.1.0). Detection decays at DetectionDecay per second, so
            // a creature that lost you fell to Unaware about 2 s later whatever SearchDuration said, and the
            // documented "walks to your last known position and searches it" barely ran; a creature told
            // where you were by an ally lost the call in under a second. While the pair's search window is
            // open (sensed or told within SearchDuration), the floor is Suspicious - which searches, and
            // never attacks or calls for help. The window is TimeSinceSeen, which only resets on a real
            // stimulus, so this cannot latch.
            bool searching = trk.HasEverSeen && trk.TimeSinceSeen < cfg.SearchDuration;
            if (next == VanillaAlertness.Suspicious && det < UnawareFloor && !searching)
                next = VanillaAlertness.Unaware;

            // -----------------------------------------------------------------------------
            // COMMIT - v1 lines 35-38, re-expressed against the Track contract
            // -----------------------------------------------------------------------------
            // v1 assigned the state and then compared against a snapshot it took at the top to
            // decide whether to zero its dwell timer. v2 puts that invariant inside
            // Track.EnterState, which zeroes TimeInCurrentState AND re-arms the once-per-entry
            // flee roll, so this is the same rule with the bookkeeping in one place instead of
            // at every call site that moves a rung. The explicit inequality is still here rather
            // than an unconditional EnterState (which no-ops on re-entry) because the ELSE arm -
            // aging the dwell timer - is the half that has no home inside EnterState.
            if (next != trk.State) trk.EnterState(next);
            else trk.TimeInCurrentState += dt;

            // THE FORCE-ALERT FLOOR, RE-APPLIED AS THE LAST ACT OF THE LADDER. Perception applies
            // it at the end of the sensing pass, but the ladder runs afterwards and can lower the
            // rung, so a floor applied only there would be overwritten on every single
            // evaluation - the directive would silently do nothing at all. Idempotent, one field
            // test for the overwhelming majority of creatures that carry no directive, and it
            // goes through EnterState for the same reason everything else here does.
            Perception.ApplyForceAlert(ref trk, in dir);

            if (decision != null)
            {
                decision.State = trk.State;

                // A RESTATEMENT OF THE SENSING PASS'S ANSWER, NOT A SECOND COMPUTATION - it is
                // the same trk.Detection this ladder was driven by, so the decision cannot end up
                // reporting a rung and a detection level that disagree with each other.
                decision.DetectionLevel = det;

                decision.Debug.State = trk.State;
                decision.Debug.DetectionLevel = det;
            }

            return trk.State;
        }
    }
}
