namespace ShadowsOfMidgard
{
    /// <summary>
    /// The per-creature state the group decision needs and that no v2 record has a home for.
    ///
    /// WHY IT IS A PARAMETER AND NOT A DICTIONARY IN <see cref="GroupEvaluator"/>. v1 kept both of
    /// these on <c>AwarenessData</c>, a per-creature object the mod owned. v2's equivalent is
    /// <see cref="CreatureState"/>, whose lifetime is already managed by
    /// <see cref="CreatureRegistry"/> and its sweep - and which has no group fields, because the
    /// design deleted the ally coroutine that used to fill them (see Compat/LegacyAwareness.cs, the
    /// "group behaviour" block). A static dictionary keyed here would be a second per-creature
    /// lifetime with its own pruning problem, which is precisely the leak CreatureState's own
    /// remarks indict in v1. So the caller supplies the storage by <c>ref</c> and the evaluator
    /// stays a pure function of its inputs. THE RIGHT LONG-TERM HOME IS TWO FIELDS ON
    /// CreatureState; this struct exists so that moving them there later is a one-line change at
    /// the call site and nothing at all in here.
    ///
    /// <c>default(GroupMemory)</c> IS A VALID AND SAFE STARTING VALUE: no allies, no census, and a
    /// deadline of zero, which every real clock value is already past. That combination produces no
    /// call for help at all - see the rule-8 note on <see cref="GroupEvaluator"/>.
    /// </summary>
    public struct GroupMemory
    {
        /// <summary>
        /// Absolute <c>Time.time</c> at which this creature may next emit a call for help.
        ///
        /// AN ABSOLUTE DEADLINE, NOT v1's COUNTDOWN, AND THE CHANGE IS NOT COSMETIC. v1 held
        /// <c>TimeUntilNextAllyCall</c> and subtracted <c>dt</c> from it on every evaluation, which
        /// was sound only because v1 evaluated each creature against exactly one player - the local
        /// one. v2 evaluates a creature once per TRACKED PLAYER per pass, so a countdown would be
        /// drained N times per pass by a creature tracking N players and the ally call would fire
        /// roughly N times as often, purely as a function of how many people are nearby. A deadline
        /// is idempotent: whichever track reaches the gate first fires and pushes the deadline out,
        /// and the remaining tracks in the same pass find it closed.
        ///
        /// One consequence worth knowing: v1's countdown froze while the creature was out of
        /// combat, so a creature that disengaged with 2 s left and re-engaged a minute later still
        /// waited those 2 s. A deadline does not freeze, so a genuinely new engagement can call
        /// immediately - which is the behaviour the cooldown was trying to produce in the first
        /// place. The cooldown exists to stop a creature spamming its allies within one fight, not
        /// to tax it across fights.
        /// </summary>
        public float NextAllyCallTime;

        /// <summary>
        /// Number of creatures of this one's OWN KIND (2.1.1: its family, see <see cref="Kin"/>; until
        /// 2.1.0 any creature friendly to it) within <see cref="GroupEvaluator.NEARBY_ALLY_RADIUS"/> at
        /// the last census, or 0 for "nobody has counted". Zero is the safe value for both meanings
        /// - see the rule-8 note on <see cref="GroupEvaluator"/> - so the two do not need to be
        /// distinguished.
        ///
        /// WHOEVER FILLS THIS MUST USE THE SAME RADIUS. It is a public constant for that reason.
        /// Whoever fills it must also stamp <see cref="CensusTime"/>, or the count is ignored.
        /// </summary>
        public int NearbyAllyCount;

        /// <summary>
        /// <c>Time.time</c> at which <see cref="NearbyAllyCount"/> was last written. Zero means
        /// never - the same convention <c>PlayerProfile.SensesValid</c> uses, and it matters here
        /// because <c>Time.time</c> starts near zero after a world load and an age comparison alone
        /// would read an unsampled record as fresh for the first few seconds of a session.
        /// </summary>
        public float CensusTime;

        /// <summary>
        /// How long an ally count stays usable. One cooldown's worth: a census older than the
        /// interval it would be acted over describes a fight that has already moved, and calling
        /// for help from allies that died a minute ago is worse than not calling.
        /// </summary>
        public const float CensusMaxAge = GroupEvaluator.ALLY_CALL_COOLDOWN;

        /// <summary>Whether <see cref="NearbyAllyCount"/> is recent enough to act on.</summary>
        public bool CensusIsCurrent(float now)
        {
            if (CensusTime <= 0f) return false;

            float age = now - CensusTime;

            // Negative age means the clock restarted under us (a world reload resets Time.time), so
            // the stamp is from a previous session and describes nothing.
            return age >= 0f && age < CensusMaxAge;
        }

        /// <summary>Records a census result. The one sanctioned writer of the pair.</summary>
        public void SetCensus(int nearbyAllies, float now)
        {
            NearbyAllyCount = nearbyAllies > 0 ? nearbyAllies : 0;
            CensusTime = now;
        }
    }

    // =====================================================================================
    // GROUP BEHAVIOUR - INTENT ONLY
    // =====================================================================================
    //
    // Lifted out of v1 StealthBrain.EvaluateGroupBehavior (StealthBrain.cs:201-237) into its own
    // file. The branch structure, both cooldowns and both ally thresholds are unchanged.
    //
    // -------------------------------------------------------------------------------------
    // THIS EVALUATOR DECIDES. IT DOES NOT ACT.
    // -------------------------------------------------------------------------------------
    // The answer is `decision.GroupBehavior` and nothing else. v1 got this half right - its
    // EvaluateGroupBehavior emitted intent cleanly, and then DetermineAction, four lines later in
    // the same file, reached out and called BehaviorSystem.CallNearbyAllies itself
    // (StealthBrain.cs:255-260), so the brain mutated other creatures' awareness from inside an
    // evaluation. That is what made the brain non-reentrant: evaluating creature A wrote detection
    // and state onto creatures B and C, whose own evaluations later in the same pass then read
    // values the pass itself had produced, with the outcome depending on iteration order. Nothing
    // in this file may call into the act layer. The caller reads `decision.GroupBehavior.CallForHelp`
    // and `AlertRadius` and performs the call once the whole pass is over.
    //
    // -------------------------------------------------------------------------------------
    // WHERE THE ALLY COUNT COMES FROM - AND WHAT HAPPENS WHILE IT COMES FROM NOWHERE.
    // -------------------------------------------------------------------------------------
    // v1 filled its count from a Physics.OverlapSphere run by a coroutine, deliberately off the
    // read path. v2 deleted the coroutine layer and has not replaced the census; Compat's
    // projection of the frozen `AwarenessData.NearbyAlliesCount` field says so in as many words and
    // refuses to re-derive it.
    //
    // THIS FILE RUNS NO PHYSICS QUERY. It executes once per (creature, player) pair per evaluation,
    // at up to 20 Hz per creature; an OverlapSphere there is exactly the cost the amortisation
    // pattern exists to avoid, and it would be paid N times over for a creature tracking N players
    // even though the answer cannot differ between them. The count arrives through
    // <see cref="GroupMemory"/>, written by whatever eventually runs the census on its own cadence.
    //
    // RULE 8, ANSWERED EXPLICITLY BECAUSE THE BRIEF ASKS FOR IT. With no census available the count
    // is 0. Zero allies means IsPartOfGroup is false, which means NEITHER branch is entered, which
    // means CallForHelp is never emitted and `decision.GroupBehavior` stays all-default. That is
    // the answer that produces LESS coordinated aggression, and it is what `default(GroupMemory)`
    // gives you for free. The plausible-looking alternative - assume the creature has allies until
    // told otherwise - fails upward: it would have every unsampled creature recruiting its
    // neighbourhood, which is strictly more aggression than vanilla, in the one direction never
    // allowed. A stale count is treated the same way as a missing one, via
    // GroupMemory.CensusIsCurrent.
    //
    // THREADING. Main thread only. ALLOCATION. None.
    // =====================================================================================

    /// <summary>
    /// Phase 8 of the brain: whether this creature wants to pull its neighbours into the fight.
    /// </summary>
    public static class GroupEvaluator
    {
        /// <summary>
        /// Radius, in metres, that a call for help covers - and therefore the radius any ally
        /// census must count over, or the decision is made from one number and executed against a
        /// different one. v1's NEARBY_ALLY_RADIUS; the name is kept so the two versions grep alike.
        /// </summary>
        public const float NEARBY_ALLY_RADIUS = 30f;

        /// <summary>
        /// Seconds between calls for help while ENGAGED. v1's ALLY_CALL_COOLDOWN. Short, because an
        /// engaged creature is in a fight that is actively going badly for somebody.
        /// </summary>
        public const float ALLY_CALL_COOLDOWN = 3f;

        /// <summary>
        /// Multiplier applied to the cooldown while merely ALERTED - 4.5 s. An alerted creature is
        /// less certain and should not summon the neighbourhood at the same rate as one that is
        /// actually being hit. v1 wrote this as <c>ALLY_CALL_COOLDOWN * 1.5f</c> at the call site.
        /// </summary>
        public const float AlertedCooldownMultiplier = 1.5f;

        /// <summary>Allies required before an engaged creature asks for a coordinated attack.</summary>
        public const int MinAlliesForCoordinatedAttack = 2;

        /// <summary>Allies required before an alerted creature calls at all.</summary>
        public const int MinAlliesForAlertedCall = 1;

        /// <summary>
        /// Fills <paramref name="decision"/>'s group behaviour packet for one (creature, player)
        /// pair and advances the shared per-creature cooldown in <paramref name="mem"/>.
        ///
        /// Run AFTER the state ladder; it reads <c>trk.State</c>.
        ///
        /// <paramref name="mem"/> is PER CREATURE, not per track - the cooldown and the ally census
        /// are both facts about the creature, and passing a different one per player would restore
        /// exactly the N-times-too-fast firing the absolute deadline exists to prevent.
        ///
        /// <paramref name="cs"/>, <paramref name="p"/> and <paramref name="dir"/> are unused by the
        /// arithmetic; they are in the signature so all five evaluators take the same tuple and the
        /// brain can call them in a straight line. <paramref name="cfg"/> is read for one thing: the
        /// server's EnableCallForHelp switch (2.1.1).
        /// </summary>
        public static void EvaluateGroupBehavior(CreatureState cs, in PlayerProfile p, in Directives dir,
                                                 ref Track trk, StealthConfigModel cfg,
                                                 StealthDecision decision, ref GroupMemory mem, float now)
        {
            if (decision == null) return;

            // v1 opened with `decision.GroupBehavior = new GroupBehavior()`. Kept: CoordinatedAttack
            // and MinAlliesForGroupAction are written in only one branch each, so a recycled
            // decision would otherwise carry the previous player's coordination answer.
            decision.GroupBehavior = default(GroupBehavior);

            // A count nobody wrote, or wrote too long ago, is not evidence of allies. See the
            // rule-8 note in the file header for why 0 is the safe reading of both.
            int allies = mem.CensusIsCurrent(now) ? mem.NearbyAllyCount : 0;

            // v1's AwarenessData.IsPartOfGroup, derived rather than stored. The coroutine that
            // owned both fields set it as exactly `allyCount > 0` (v1 CoroutineManager.cs:124), and
            // a second stored flag is a second thing that can disagree with the count it summarises
            // - the same defect Track.CanSense was made a derived property to avoid.
            bool isPartOfGroup = allies > 0;

            // The persistent per-pair rung; Track.EnterState is its only writer.
            VanillaAlertness state = trk.State;

            bool cooldownElapsed = now >= mem.NextAllyCallTime;

            // Told, not sensed: it answers a call but does not relay it (2.1.0). See Track.Told.
            if (trk.Told) isPartOfGroup = false;

            // The server's switch (2.1.1, `1 - Systems / EnableCallForHelp`). Off = this creature is
            // treated as alone, so neither branch below is entered and no call is ever emitted.
            if (cfg != null && !cfg.EnableCallForHelp) isPartOfGroup = false;

            if (state == VanillaAlertness.Engaged && isPartOfGroup)
            {
                if (cooldownElapsed)
                {
                    decision.GroupBehavior.CallForHelp = true;
                    decision.GroupBehavior.AlertRadius = NEARBY_ALLY_RADIUS;

                    // A pair is a flank; one ally is just a second creature running at you. The
                    // threshold is what separates "help me" from "let us surround it".
                    decision.GroupBehavior.CoordinatedAttack = allies >= MinAlliesForCoordinatedAttack;

                    decision.GroupBehavior.MinAlliesForGroupAction = MinAlliesForCoordinatedAttack;
                    mem.NextAllyCallTime = now + ALLY_CALL_COOLDOWN;
                }
            }
            else if (state == VanillaAlertness.Alerted && isPartOfGroup)
            {
                // The `allies >= 1` half of this condition is implied by isPartOfGroup and is v1's
                // code unchanged. It is kept rather than simplified away because it is the branch's
                // own statement of its threshold: the two branches differ in exactly three numbers -
                // the ally floor, the cooldown and MinAlliesForGroupAction - and reading one of them
                // out of a shared predicate above would hide that.
                if (cooldownElapsed && allies >= MinAlliesForAlertedCall)
                {
                    decision.GroupBehavior.CallForHelp = true;
                    decision.GroupBehavior.AlertRadius = NEARBY_ALLY_RADIUS;

                    // Never coordinated from Alerted: the creature has not confirmed a fight, and a
                    // coordinated attack on a target nobody has engaged is a pack of creatures
                    // converging on a coordinate.
                    decision.GroupBehavior.CoordinatedAttack = false;

                    decision.GroupBehavior.MinAlliesForGroupAction = MinAlliesForAlertedCall;
                    mem.NextAllyCallTime = now + ALLY_CALL_COOLDOWN * AlertedCooldownMultiplier;
                }
            }
            else
            {
                // Already false from the reset above; v1 wrote it explicitly and so does this, because
                // "no call for help" is this branch's answer rather than the absence of one.
                decision.GroupBehavior.CallForHelp = false;
            }

            // The EFFECTIVE count - what the decision was actually made from - not the raw field. A
            // debug overlay showing four allies next to a creature that refused to call because the
            // census had expired sends whoever is reading it after the wrong subsystem.
            decision.Debug.NearbyAlliesCount = allies;
            decision.Debug.ShouldCallForHelp = decision.GroupBehavior.CallForHelp;
            decision.Debug.AlertRadius = decision.GroupBehavior.AlertRadius;
        }
    }
}
