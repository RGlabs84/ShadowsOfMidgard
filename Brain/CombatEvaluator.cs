using UnityEngine;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // COMBAT - A STANCE, NOT AN ATTACK SCHEDULE
    // =====================================================================================
    //
    // WHAT THIS EVALUATOR DOES NOT DO. It never decides that a swing happens, never touches an
    // attack timer and never shortens a cooldown. Vanilla owns weapon selection, wind-up, recovery
    // and reach; every number below is a STANCE that the act layer folds into how the creature
    // approaches, not into how hard or how often it hits. That distinction is the difference
    // between a stealth mod and a difficulty mod, and it is why AggressionLevel is consumed as a
    // tactic (v1 BehaviorSystem.ExecuteCombat is explicit: "tactics only, not frequency").
    //
    // THE LADDER IS DELIBERATELY NOT MONOTONIC IN AGGRESSION.
    //   Engaged   - full commitment. Close to 2.5 m, aggression 1.0, no spacing, and FavorDefense
    //               only once the creature is genuinely hurt.
    //   Alerted   - willing to fight but not committed: a wider 3 m stand-off, ShouldKeepDistance
    //               on, aggression 0.7, and FavorDefense UNCONDITIONALLY true. A creature that has
    //               not closed to grips yet has no reason to eat a hit. These are a published
    //               stance only: nothing in SoM moves a creature on them (vanilla owns the
    //               approach, see BehaviorSystem), so a creature circling a player is vanilla's
    //               lost-sight fallback, never this branch.
    //   Suspicious- no attack at all. A creature that merely suspects something must never open with
    //               a swing; that is the behaviour the whole stealth model exists to produce.
    //   otherwise - zeroed. Unaware, and every state reached while fleeing, produce no combat
    //               opinion whatsoever.
    //
    // BOTH ATTACKING BRANCHES ARE FLEE-GATED, and the gate is on the FLEE DIRECTIVE, not on health.
    // A creature that has decided to retreat must not simultaneously be told to pursue: v1's flee
    // path calls ResetAI so it does not attack while fleeing, and a ShouldPursue left true here
    // would have the act layer re-acquire the target on the very next frame and cancel the retreat.
    // Falling through to the final else - priority None, no pursuit - is what lets the flee actually
    // happen. This is why the two `&& !decision.Flee.ShouldFlee` clauses are not redundant with
    // anything the flee evaluator does.
    //
    // -------------------------------------------------------------------------------------
    // WHAT CHANGED FROM v1 - the complete list.
    // -------------------------------------------------------------------------------------
    //  1. INPUTS: per-pair Track instead of the single per-creature AwarenessData.
    //  2. SelfHealthPercent was computed by the brain's phase 3 into AwarenessData. v2 has no such
    //     field on any persistent record, so it is read here through SelfHealthPercent(CreatureState)
    //     - one implementation, shared with the flee evaluator, which needs the same number on the
    //     same pass. An overload takes it explicitly for a brain that has already read it.
    //  3. TargetPriority is written straight onto the decision. v1 stored it on AwarenessData and
    //     then copied it across; the compat layer projects the decision's value instead.
    //
    // THREADING. Main thread only. ALLOCATION. None.
    // =====================================================================================

    /// <summary>
    /// Phase 7 of the brain: the combat stance for one (creature, player) pair. Ported from v1
    /// <c>Systems/StealthBrain/CombatEvaluator.cs</c>.
    /// </summary>
    public static class CombatEvaluator
    {
        /// <summary>
        /// Fraction of max health below which the creature is in real trouble. Used here only as
        /// the Engaged branch's <c>DamageThreshold</c> hint; the flee evaluator owns the decision
        /// that actually acts on it. The name and value are v1's and are public v1 surface.
        /// </summary>
        public const float HEALTH_CRITICAL_THRESHOLD = 0.25f;

        /// <summary>
        /// Fraction of max health below which an engaged creature starts favouring defence. Also
        /// v1's name and value.
        /// </summary>
        public const float HEALTH_LOW_THRESHOLD = 0.50f;

        /// <summary>Melee commitment range once engaged.</summary>
        public const float EngagedAttackRange = 2.5f;

        /// <summary>Stand-off range while alerted but not yet committed.</summary>
        public const float AlertedAttackRange = 3f;

        private const float EngagedAggression = 1f;
        private const float AlertedAggression = 0.7f;
        private const float SuspiciousAggression = 0.3f;

        /// <summary>
        /// Fills <paramref name="decision"/>'s combat directive, target priority and pursuit flag
        /// for one (creature, player) pair, reading the creature's health off
        /// <paramref name="cs"/>.
        ///
        /// Run AFTER the state ladder (it reads <c>trk.State</c>) and AFTER the flee evaluator (both
        /// attacking branches are gated on <c>decision.Flee.ShouldFlee</c>).
        /// </summary>
        public static void EvaluateCombat(CreatureState cs, in PlayerProfile p, in Directives dir,
                                          ref Track trk, StealthConfigModel cfg,
                                          StealthDecision decision)
        {
            EvaluateCombat(cs, p, dir, ref trk, cfg, decision, SelfHealthPercent(cs));
        }

        /// <summary>
        /// The full form, for a caller that has already read the creature's health this pass - the
        /// flee evaluator needs the identical number, and <c>Character.GetHealth</c> is a ZDO-backed
        /// read that would otherwise be paid twice per (creature, player) pair at 20 Hz.
        ///
        /// <paramref name="p"/> and <paramref name="dir"/> are unused by the arithmetic; they are in
        /// the signature so all five evaluators take the same (creature, player, directives, track)
        /// tuple and the brain calls them in a straight line. A per-creature profile deliberately
        /// does NOT scale aggression: AIProfile's multipliers are all sensing dials, and quietly
        /// making a "keen-eyed" archetype also hit harder is exactly the surprise that gets an
        /// interop contract distrusted.
        /// </summary>
        public static void EvaluateCombat(CreatureState cs, in PlayerProfile p, in Directives dir,
                                          ref Track trk, StealthConfigModel cfg,
                                          StealthDecision decision, float selfHealthPercent)
        {
            if (decision == null) return;

            // v1 opened with `decision.Combat = new CombatDirective()`. Kept for the same reason as
            // in MovementEvaluator: three of the six fields are written in only one branch, so a
            // recycled decision would otherwise donate the previous player's attack range and
            // damage threshold to this one.
            decision.Combat = default(CombatDirective);

            // The persistent per-pair rung. Track.EnterState is its only writer, so it cannot
            // disagree with the dwell timer the way a separately assigned copy can.
            VanillaAlertness state = trk.State;

            if (state == VanillaAlertness.Engaged && !decision.Flee.ShouldFlee)
            {
                decision.Combat.ShouldAttack = true;
                decision.Combat.OptimalAttackRange = EngagedAttackRange;
                decision.Combat.ShouldKeepDistance = false;
                decision.Combat.AggressionLevel = EngagedAggression;

                // Conditional here and unconditional in the Alerted branch below - see the ladder
                // note in the file header. An engaged creature only backs off once it is hurt.
                decision.Combat.FavorDefense = selfHealthPercent < HEALTH_LOW_THRESHOLD;

                decision.Combat.DamageThreshold = HEALTH_CRITICAL_THRESHOLD;
                decision.TargetPriority = TargetPriority.Immediate;
                decision.ShouldPursue = true;
            }
            else if (state == VanillaAlertness.Alerted && !decision.Flee.ShouldFlee)
            {
                decision.Combat.ShouldAttack = true;
                decision.Combat.OptimalAttackRange = AlertedAttackRange;
                decision.Combat.ShouldKeepDistance = true;
                decision.Combat.AggressionLevel = AlertedAggression;
                decision.Combat.FavorDefense = true;
                decision.Combat.DamageThreshold = HEALTH_LOW_THRESHOLD;
                decision.TargetPriority = TargetPriority.Confirmed;
                decision.ShouldPursue = true;
            }
            else if (state == VanillaAlertness.Suspicious)
            {
                // NOT flee-gated, and it does not need to be: this branch grants nothing a fleeing
                // creature could act on. ShouldAttack is false and ShouldPursue is false; the
                // aggression figure is a posture hint only. Adding a gate here would be a fourth
                // branch that answers identically, and the reader would then have to work out why
                // one of the three had a different shape.
                decision.Combat.ShouldAttack = false;
                decision.Combat.AggressionLevel = SuspiciousAggression;
                decision.Combat.FavorDefense = false;
                decision.TargetPriority = TargetPriority.Secondary;
                decision.ShouldPursue = false;
            }
            else
            {
                // Unaware, and every state reached while fleeing. Explicit rather than relying on
                // the zeroed directive above, because these four writes are the answer, not the
                // absence of one - and because TargetPriority and ShouldPursue live on the decision,
                // not on the directive that was just reset.
                decision.Combat.ShouldAttack = false;
                decision.Combat.AggressionLevel = 0f;
                decision.Combat.FavorDefense = false;
                decision.TargetPriority = TargetPriority.None;
                decision.ShouldPursue = false;
            }

            decision.Debug.AggressionLevel = decision.Combat.AggressionLevel;
        }

        /// <summary>
        /// The creature's health as a 0..1 fraction of its maximum, or 1 when it cannot be read.
        ///
        /// PUBLIC AND SHARED ON PURPOSE. The flee evaluator compares the same number against the
        /// same two thresholds on the same pass; two derivations of "how hurt is it" that round or
        /// clamp differently would let a creature flee and commit to melee in the same evaluation.
        ///
        /// UNREADABLE DEFAULTS TO FULL HEALTH, WHICH IS THE VANILLA FLOOR HERE. The value drives
        /// FavorDefense and, through the flee evaluator, the retreat rolls - all of them behaviours
        /// vanilla does not have at all. Full health switches every one of them off, so a creature
        /// SoM cannot read behaves like a vanilla creature. The opposite default, 0, would read as
        /// "critically wounded" and make an unreadable creature flee permanently, which is a
        /// far louder failure than the one it would be guarding against.
        /// </summary>
        public static float SelfHealthPercent(CreatureState cs)
        {
            // Unity's overloaded ==, so a destroyed wrapper is caught as well as a null reference.
            if (cs == null || !cs.Alive) return 1f;

            Character c = cs.Creature;
            float max = c.GetMaxHealth();

            // Guards a divide by zero and, more importantly, the NaN it produces: every comparison
            // against NaN is false, so a NaN here would make FavorDefense silently false forever
            // rather than throwing anywhere a log would show it.
            if (max <= 0f || float.IsNaN(max)) return 1f;

            float h = c.GetHealth();
            if (float.IsNaN(h)) return 1f;

            return Mathf.Clamp01(h / max);
        }
    }
}
