using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// =====================================================================================
    /// SHOULD THIS CREATURE BREAK OFF? Two health branches and one probabilistic one.
    /// =====================================================================================
    ///
    /// Ported from v1 <c>Systems/StealthBrain/FleeEvaluator.cs</c>: the same two branches in the
    /// same order, the same three thresholds, the same 15 s / 8 s return waits, the same
    /// <c>Lerp(0.7, 0, healthRatio)</c> confidence curve and the same
    /// <c>creature + away * 50</c> retreat target. One thing changed, and it had to.
    ///
    /// -------------------------------------------------------------------------------------
    /// THE RATE CORRECTION - THE ONE DELIBERATE BEHAVIOUR CHANGE IN THIS FILE
    /// -------------------------------------------------------------------------------------
    /// v1's strategic branch ran, on EVERY evaluation:
    ///
    ///     float strategicConfidence = Mathf.Lerp(0.7f, 0f, healthRatio);
    ///     if (strategicConfidence &gt; Random.value) { ...flee... }
    ///
    /// That is a Bernoulli trial per evaluation, so the probability of fleeing per SECOND is
    /// (1 - (1-p)^n) for n evaluations per second - i.e. it is a function of the evaluation
    /// cadence, not of the design. v1 got away with it because its Overmind evaluated on a fixed
    /// frame stride, so n was merely an accident; v2's scheduler tiers by distance to the
    /// nearest tracked player, so n varies by an order of magnitude across the creature
    /// population. Left alone, a wounded creature's willingness to retreat would depend on how
    /// far away the nearest player happened to be - a distant one would be measurably braver, a
    /// near one measurably more cowardly, and the cause would be invisible to anyone tuning the
    /// numbers. This is a behaviour change that ANY tiered scheduler introduces, including the
    /// base architecture; it is not specific to the throughput design.
    ///
    /// THE PLAN SANCTIONS TWO FIXES AND THIS FILE TAKES THE SECOND: roll ONCE PER STATE ENTRY
    /// and remember the outcome, in <see cref="Track.FleeRolled"/> /
    /// <see cref="Track.FleeRollPassed"/>, which <see cref="Track.EnterState"/> re-arms. Three
    /// reasons it beats the rate-corrected alternative (<c>1 - Pow(1 - p, dt)</c>), in
    /// descending order of how much they cost to get wrong:
    ///
    ///   1. THE FROZEN COMPAT SURFACE ALREADY DEPENDS ON IT. <c>AwarenessSystem.Project</c>
    ///      reads <c>fleeing = trk.FleeRollPassed</c> and derives <c>CurrentFleeReason</c>,
    ///      <c>CurrentAction</c>, <c>TimeSpentFleeing</c>, <c>TargetPriority</c>,
    ///      <c>AggressionLevel</c> and <c>LastDecisionReason</c> from it - six fields of v1's
    ///      public API. Rate-correcting instead would leave those fields permanently reporting
    ///      "not fleeing", and repairing that would mean editing a foundation file.
    ///   2. IT IS CADENCE-INDEPENDENT BY CONSTRUCTION, not merely corrected for. There is
    ///      exactly one trial per state entry however often the pair is evaluated, so the
    ///      scheduler cannot influence the outcome at all - and a bug report can be replayed,
    ///      because the answer does not depend on how many times the creature happened to be
    ///      visited.
    ///   3. IT REMOVES A SECOND DEFECT v1 SHIPPED. Re-rolling every evaluation also made
    ///      <c>ShouldFlee</c> itself flicker: a wounded creature drew true, ran one frame, drew
    ///      false, turned back, at up to 20 Hz. Movement, combat and the action ladder all read
    ///      that flag, so the creature visibly stuttered instead of retreating. A remembered
    ///      roll is stable for as long as the rung is.
    ///
    /// WHAT THE ONCE-PER-ENTRY RULE COSTS, STATED PLAINLY: a creature that enters a rung at 49%
    /// health, rolls the ~1.4% chance that health implies and fails, does not re-roll as it
    /// drops to 26% within that same rung. It is committed until the rung changes - which combat
    /// does constantly - or until health passes below
    /// <see cref="HEALTH_CRITICAL_THRESHOLD"/>, where the unconditional branch takes over anyway.
    /// The alternative - re-rolling on each re-entry into the health window - would hand back a
    /// per-evaluation trial through the back door the moment health oscillated around the
    /// threshold, which is exactly what damage-plus-regen does.
    ///
    /// ONLY THE STRATEGIC BRANCH TOUCHES THE ROLL FIELDS. The critical branch is unconditional
    /// and must stay that way (see there), and the compat projection infers "a passed roll can
    /// only have come from the strategic branch" to report a reason without duplicating these
    /// thresholds. Setting <see cref="Track.FleeRollPassed"/> from the critical branch would
    /// silently make that inference wrong.
    ///
    /// THREADING. Main thread only: <c>UnityEngine.Random</c>, Unity transforms and ZDO reads.
    /// </summary>
    public static class FleeEvaluator
    {
        /// <summary>How far from the player the retreat target is placed, in metres. v1 verbatim.</summary>
        public const float STRATEGIC_RETREAT_DISTANCE = 50f;

        /// <summary>Health fraction below which retreat is unconditional. v1 verbatim.</summary>
        public const float HEALTH_CRITICAL_THRESHOLD = 0.25f;

        /// <summary>Health fraction below which retreat is rolled for. v1 verbatim.</summary>
        public const float HEALTH_LOW_THRESHOLD = 0.50f;

        /// <summary>Seconds before a critically wounded creature considers returning. v1 verbatim.</summary>
        public const float CriticalReturnWaitTime = 15f;

        /// <summary>Seconds before a strategically retreating creature considers returning. v1 verbatim.</summary>
        public const float StrategicReturnWaitTime = 8f;

        /// <summary>Reported confidence for the unconditional branch. v1 verbatim.</summary>
        public const float CriticalFleeConfidence = 0.95f;

        /// <summary>Confidence at the bottom of the strategic curve - <c>Lerp</c>'s "from". v1 verbatim.</summary>
        public const float StrategicConfidenceMax = 0.7f;

        /// <summary>
        /// Decides whether this creature should break off from this player, and writes the answer
        /// into <paramref name="decision"/>. Returns <c>decision.Flee.ShouldFlee</c>.
        ///
        /// Reads <see cref="Track.State"/> and the two roll fields; writes ONLY the two roll
        /// fields back. Nothing else on the track is a flee output - v1 kept
        /// <c>TimeSpentFleeing</c>, <c>FleeStartHealth</c> and <c>FleeDirection</c> on its
        /// per-creature record, and all three are gone on purpose: the first two are projected
        /// by <c>AwarenessSystem</c> from state that v2 actually persists, and the third is
        /// recoverable from <c>decision.Flee.FleeTarget</c> (see the flee-target block below),
        /// so storing it would be a second copy of one fact.
        ///
        /// NO <c>dt</c> PARAMETER, unlike v1's. Its only use there was accumulating
        /// <c>TimeSpentFleeing</c>; taking a delta this method does not integrate would invite
        /// the next reader to integrate something with it.
        ///
        /// <paramref name="decision"/> may be null, in which case only the once-per-entry roll is
        /// resolved onto the track - the same tolerance <see cref="StateEvaluator"/> has, for the
        /// same parity-harness reason.
        ///
        /// <paramref name="dir"/> and <paramref name="cfg"/> are unused: all three flee thresholds
        /// were compile-time constants in v1 and stayed that way, and no directive moves them. They
        /// are in the signature so that every evaluator takes the same (creature, player,
        /// directives, track, config, decision) tuple and the brain can call the phases in a
        /// straight line - the same reason MovementEvaluator carries an unused player profile.
        /// </summary>
        public static bool EvaluateFleeing(CreatureState cs, in PlayerProfile p, in Directives dir,
                                           ref Track trk, StealthConfigModel cfg,
                                           StealthDecision decision)
        {
            // EVERYTHING IS COMPUTED INTO LOCALS AND COMMITTED ONCE, AT THE BOTTOM. v1 wrote into
            // the decision as it went and opened with `decision.Flee = new FleeDirective()` to stop
            // its own earlier writes leaking. That shape is not safe against a RECYCLED decision:
            // any early return after a partial write leaves the previous (creature, player) pair's
            // flee directive, confidence and debug block sitting on this pair's answer, and the
            // symptom - one player's creature reported as retreating from another player - is the
            // exact failure StealthDecision.Reset's remarks describe. One commit point means every
            // path through this method produces a complete, self-consistent answer.
            FleeDirective f = default(FleeDirective);
            float fleeConfidence = 0f;

            // Nullable because "not measured" is a different fact from "measured at 100%", and the
            // debug block is explicitly built to carry that distinction. Nullable<float> is a
            // struct; this allocates nothing.
            float? selfHealthDebug = null;
            float? playerHealthDebug = null;

            // Unity's overloaded == via CreatureState.Alive, so a destroyed creature is caught as
            // well as a null record. The body below dereferences the cached transform and Character.
            //
            // BOTH v1 BRANCHES REQUIRED Alerted OR ABOVE, so that gate is hoisted here rather than
            // repeated in each. It is not merely a tidy-up: it is what keeps the two health reads
            // off the common path. The overwhelming majority of live tracks are Unaware or
            // Suspicious, and GetHealth/GetMaxHealth are hashed ZDO lookups - paying for them on
            // every pair at 20 Hz to answer a question that cannot come out yes would be one of the
            // larger unforced costs in the brain.
            if (cs != null && cs.Alive && trk.State >= VanillaAlertness.Alerted)
            {
                float selfHealth = HealthFraction(cs.Creature);
                float playerHealth = HealthFraction(p != null ? p.Player : null);

                selfHealthDebug = selfHealth;
                playerHealthDebug = playerHealth;

                // BOSSES DO NOT RUN. Vanilla never gates its flee logic on m_boss - boss prefabs
                // simply ship with m_fleeIfLowHealth = 0 and m_fleeIfNotAlerted = false, so vanilla
                // bosses never reach BaseAI.Flee by construction (decompile L5997-6048). SoM's
                // health thresholds know nothing about that convention and would happily order
                // Bonemass into a strategic retreat at 49% health. The gate sits INSIDE the health
                // test so the common case - an unhurt alerted creature - never pays for it, and
                // BEFORE both branches AND the roll, because Track.FleeRollPassed is projected to
                // other mods as "this creature is fleeing" (AwarenessSystem) and must never be set
                // for a creature that is not permitted to.
                if (selfHealth < HEALTH_LOW_THRESHOLD && !IsFleePermitted(cs.Creature))
                {
                    // Fall through to the commit with the default (not fleeing) directive. The
                    // debug health fields above stay written - the creature WAS measured, it is
                    // simply not allowed to act on the number.
                }
                else if (selfHealth < HEALTH_CRITICAL_THRESHOLD)
                {
                    // UNCONDITIONAL IN v1, AND DELIBERATELY STILL UNCONDITIONAL. This branch takes
                    // no Bernoulli trial, so it never depended on the evaluation cadence and there
                    // is nothing here to rate-correct - do not "fix" it to match the branch below.
                    // It is also why it must not touch Track.FleeRolled/FleeRollPassed: those
                    // fields mean "the strategic roll was taken", and the compat projection reads
                    // them that way.
                    f.ShouldFlee = true;
                    f.Reason = FleeReason.HealthCritical;
                    f.HealthThreshold = HEALTH_CRITICAL_THRESHOLD;
                    f.IsStrategicRetreat = true;
                    f.ReturnWaitTime = CriticalReturnWaitTime;
                    fleeConfidence = CriticalFleeConfidence;
                }
                else if (selfHealth < HEALTH_LOW_THRESHOLD)
                {
                    // healthRatio lands in [0.5, 1) for this branch, so the curve yields (0, 0.35] -
                    // v1's 0.7 is only reachable at zero health, which the branch above owns. Kept
                    // as the same Lerp against the same endpoints rather than simplified to the
                    // reachable range, because the parity harness asserts on this expression.
                    float healthRatio = selfHealth / HEALTH_LOW_THRESHOLD;
                    float strategicConfidence = Mathf.Lerp(StrategicConfidenceMax, 0f, healthRatio);

                    // THE ROLL. Once per state entry - see the type remarks for the whole argument.
                    // Note where the memo is armed: EnterState clears both fields, so a track that
                    // has held this rung for a minute has already answered this question and a
                    // track that just escalated has not. The trial therefore happens on the first
                    // evaluation after the creature becomes wounded enough to consider retreating,
                    // at the health it holds then.
                    if (!trk.FleeRolled)
                    {
                        trk.FleeRolled = true;
                        trk.FleeRollPassed = strategicConfidence > UnityEngine.Random.value;
                    }

                    if (trk.FleeRollPassed)
                    {
                        f.ShouldFlee = true;
                        f.Reason = FleeReason.StrategicRetreat;
                        f.HealthThreshold = HEALTH_LOW_THRESHOLD;
                        f.IsStrategicRetreat = true;
                        f.ReturnWaitTime = StrategicReturnWaitTime;

                        // The CURRENT curve value, not the value the roll was taken at. It is a
                        // reported confidence, not the trial, so it should track the creature's
                        // present condition; only the yes/no is memoised.
                        fleeConfidence = strategicConfidence;
                    }
                }

                // ---------------------------------------------------------------------
                // THE RETREAT TARGET - v1 lines 55-61, unchanged arithmetic
                // ---------------------------------------------------------------------
                if (f.ShouldFlee)
                {
                    Vector3 selfPos = cs.Tf.position;

                    // v1 read `p.transform.position` directly. v2 cannot: the profile is the
                    // creature's view of a player who may be a remote peer whose body is not
                    // loaded, and PlayerProfile keeps its LAST KNOWN position rather than zeroing
                    // it, so PoseValid is the flag that says whether that position means anything
                    // now. The fallbacks run down to the creature's own position, which yields a
                    // zero direction and therefore a retreat target equal to where the creature
                    // already stands - "nowhere to run", the honest answer when the threat cannot
                    // be located. Every rung of the chain is creature-relative, so FleeTarget can
                    // never come out as world origin, which is the failure the remarks on
                    // StealthDecision.SearchTarget describe and the reason a Vector3 output needs
                    // a defined "no answer" value at all.
                    Vector3 threatPos = (p != null && p.PoseValid)
                        ? p.Position
                        : (trk.HasEverSeen ? trk.LastKnownPosition : selfPos);

                    // Unity's `normalized` already answers Vector3.zero for a degenerate vector
                    // rather than dividing by zero, which is what makes the coincident-position
                    // case above resolve to "stay put" instead of to a NaN direction.
                    Vector3 awayDir = (selfPos - threatPos).normalized;

                    f.FleeTarget = selfPos + awayDir * STRATEGIC_RETREAT_DISTANCE;
                }
            }

            // -----------------------------------------------------------------------------
            // COMMIT - the only place this method writes to the decision
            // -----------------------------------------------------------------------------
            if (decision != null)
            {
                decision.Flee = f;

                // Zero when not fleeing, which is exactly what Reset() leaves behind. Written on
                // every path rather than only inside the flee branches, because v1's version - set
                // only on a flee - is what lets a recycled decision report the previous pair's
                // confidence next to this pair's "not fleeing".
                decision.FleeConfidence = fleeConfidence;

                // The three flee debug fields are written on every pass, as v1 wrote them: they are
                // Nullable, and leaving them null would say "this evaluator did not run", which is
                // a different and misleading fact for a track that ran and decided not to flee.
                decision.Debug.FleeReason = f.Reason;
                decision.Debug.FleeThreshold = f.HealthThreshold;
                decision.Debug.IsStrategicRetreat = f.IsStrategicRetreat;

                // The two health fields, by contrast, stay null unless they were actually read. The
                // state gate above skips the ZDO lookups for a track below Alerted, and reporting a
                // placeholder 1.0 for a creature nobody measured would send whoever is reading the
                // overlay after the wrong subsystem.
                decision.Debug.SelfHealthPercent = selfHealthDebug;
                decision.Debug.PlayerHealthPercent = playerHealthDebug;
            }

            return f.ShouldFlee;
        }

        /// <summary>
        /// True when SoM may order this creature to retreat at all. False for bosses and for
        /// Blighted World Heart sub-bosses.
        ///
        /// TWO TESTS BECAUSE THE OBVIOUS ONE HAS A DELIBERATE HOLE IN IT. <c>Character.m_boss</c>
        /// covers every vanilla boss and any modded boss that keeps the flag - a plain field read
        /// off the publicized assembly, essentially free. But BlightedHeart FORCES
        /// <c>m_boss = false</c> on its sub-bosses (BlightedHeart/Plugin.cs:111, to stop vanilla's
        /// EnemyHud drawing a native boss bar and crashing), and marks them instead with a
        /// <c>BlightedSubBoss</c> MonoBehaviour added at spawn. The component is resolved BY NAME
        /// so SoM takes no assembly reference on a mod that may not be installed; GetComponent's
        /// answer for an absent type is simply null.
        ///
        /// COST. Both tests run only for a creature that is Alerted+ AND below 50% health - the
        /// caller's gate - so the string-based component lookup is paid by the handful of wounded
        /// combatants, never by the idle population.
        ///
        /// KNOWN LIMIT, ON PURPOSE. The component is attached by AddComponent on the peer that
        /// spawned the sub-boss and is not networked, so a sub-boss whose ZDO ownership migrates
        /// to another peer is invisible to this test there. That is why BlightedHeart also stamps
        /// its sub-bosses with SoM's networked exemption flag (StealthExemption.ZDOKey) at spawn -
        /// the stamp removes them from SoM entirely on every peer, and this test is the
        /// belt-and-braces rung for older BlightedHeart builds that do not stamp.
        /// </summary>
        public static bool IsFleePermitted(Character c)
        {
            // Unity's overloaded ==, as everywhere: a destroyed Character must not be dereferenced.
            if (c == null) return false;

            if (c.m_boss) return false;
            if (c.GetComponent("BlightedSubBoss") != null) return false;

            return true;
        }

        /// <summary>
        /// Health as a 0..1 fraction, or 1 (unhurt) for anything unreadable.
        ///
        /// PUBLIC BECAUSE THE BRAIN PACKAGE NEEDS EXACTLY ONE OF THESE. v1 computed the fraction
        /// in <c>StealthBrain</c> and stored it on the per-creature record, from where both this
        /// evaluator and <c>CombatEvaluator</c> read it (<c>FavorDefense</c> tests the same
        /// <see cref="HEALTH_LOW_THRESHOLD"/>). v2 has no such record, so the alternative to one
        /// shared helper is two divisions with two sets of guards that drift apart the first time
        /// one of them is hardened.
        ///
        /// Vanilla's <c>GetHealth</c> and <c>GetMaxHealth</c> dereference <c>m_nview</c> without
        /// a guard (decompile L9325, L9384) and throw for a Character whose Awake has not run, so
        /// the null test is not defensive politeness - this is reached from a patch-driven
        /// evaluation where a throw propagates into vanilla's own AI update.
        ///
        /// The zero and NaN guards are the same ones <c>AwarenessSystem.HealthFraction</c> uses,
        /// and they answer in the same direction: unhurt, i.e. do not flee. v1 divided without
        /// guarding either operand, and a NaN would sail through both thresholds here silently -
        /// every comparison against NaN is false, so a creature with a corrupt max health would
        /// simply never retreat and nothing would say why.
        /// </summary>
        public static float HealthFraction(Character c)
        {
            // Unity's overloaded ==, so a destroyed Character is caught as well as a null one.
            if (c == null) return 1f;
            if (c.m_nview == null) return 1f;

            float max = c.GetMaxHealth();
            if (max <= 0f || float.IsNaN(max)) return 1f;

            float current = c.GetHealth();
            if (float.IsNaN(current)) return 1f;

            return Mathf.Clamp01(current / max);
        }
    }
}
