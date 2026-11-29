using System;
using HarmonyLib;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Postfix on <c>MonsterAI.UpdateAI(float)</c> (L5957) - the point at which SoM's decision
    /// becomes vanilla AI commands.
    ///
    /// =====================================================================================
    /// WHY THE APPLY HAPPENS HERE AND NOT IN THE SCHEDULER
    /// =====================================================================================
    /// <see cref="BehaviorSystem"/>'s header states the contract and the two failure modes:
    /// <c>Character.m_moveDir</c> is written by vanilla during its own UpdateAI, so a SetMoveDir
    /// from a different phase is overwritten or overwrites depending on script execution order -
    /// a coin flip per frame; and <c>MoveTo</c> advances the pathfinder by <c>dt</c>, so calling it
    /// outside vanilla's AI tick moves the creature twice in one frame.
    ///
    /// The <c>dt</c> passed on is therefore VANILLA'S AI-tick delta, injected here, never the
    /// scheduler's per-pair evaluation delta. The two differ by an order of magnitude for a distant
    /// creature and feeding the evaluation delta to the pathfinder would teleport it.
    ///
    /// =====================================================================================
    /// WHY THIS PATCH FIRES EVEN WHEN VANILLA BAILED, AND WHY THAT IS RIGHT
    /// =====================================================================================
    /// <c>MonsterAI.UpdateAI</c> opens with <c>if (!base.UpdateAI(dt)) return false;</c> (L5959), so
    /// a postfix runs on the early-out path too. <c>__result</c> is deliberately NOT injected: the
    /// guards below - sleeping, dead, tamed, not owned, exempt - already cover every reason vanilla
    /// would have bailed that matters to SoM, and reading <c>__result</c> would add a fourth way to
    /// express the same condition.
    ///
    /// =====================================================================================
    /// THE ONE GATE THIS PATCH MUST NOT HAVE
    /// =====================================================================================
    /// v1's postfix carried a comment warning that it must NOT require an existing target:
    ///
    ///     "vanilla only acquires one once SoM reports the player as sensed, so gating on
    ///      GetTargetCreature() here is what deadlocked target acquisition"
    ///
    /// The deadlock is real and circular - SoM will not act without a target, vanilla will not
    /// acquire a target until SoM says the player is sensed - and it is preserved here as a warning
    /// because the gate looks obviously correct when you add it. There is no target test below.
    /// </summary>
    [HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.UpdateAI), new Type[] { typeof(float) })]
    internal static class P_MonsterAI_UpdateAI
    {
        // ONE scratch decision for the whole mod, rehydrated per creature immediately before use.
        // The act layer's entry points take a StealthDecision because their branch table is v1's,
        // ported verbatim; StealthIntent carries the durable half across the frame gap and this is
        // where the two meet. Reset() at the top of every use, so nothing leaks between creatures.
        private static readonly StealthDecision _scratch = new StealthDecision();

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Low)]
        private static void Postfix(MonsterAI __instance, float dt)
        {
            try
            {
                if (!Runtime.Perceiving) return;
                if (__instance == null) return;

                if (!CreatureRegistry.TryGet(__instance, out CreatureState cs) || cs == null) return;

                // Retired, not owned by this peer, exempt, no track table, dead, or an invalid view.
                // One property rather than the seven-test checklist v1 spread across its patches -
                // two of which were missing the exemption test entirely.
                if (!cs.Drivable)
                {
                    // A creature that has stopped being SoM's to drive must not be driven later from
                    // a decision made while it still was. Cheap, and it closes the window where a
                    // creature is stamped exempt mid-flight and then acts on SoM's last opinion.
                    cs.Intent.Invalidate();
                    return;
                }

                // THE EXEMPTION FLAG, live. cs.Drivable already tested the CACHED flag; this closes
                // the up-to-one-second window in which another mod has just stamped the creature and
                // RefreshExemption has not re-read it. This is the site that decides whether SoM
                // MOVES somebody else's creature, so it is the one worth paying a ZDO read for.
                if (StealthExemption.IsExempt(__instance))
                {
                    cs.Intent.Invalidate();
                    return;
                }

                Character self = cs.Creature;
                if (self == null || self.IsDead() || self.IsTamed()) return;

                // SLEEPING. Vanilla returns at L5964 when asleep and its FindEnemy skips sleeping
                // creatures as targets (L5206). v1's postfix had NO sleep guard and could re-drive a
                // sleeping creature from a cached decision up to 60 frames old - a sleeping draugr
                // walking to a search point. BehaviorSystem.Apply repeats this test; both are kept,
                // because a public entry point that assumes its caller checked something will one
                // day be called by something that did not.
                if (__instance.IsSleeping()) return;

                ref StealthIntent intent = ref cs.Intent;

                float now = Time.time;

                // No decision yet, or one too old to act on. Leaving the creature entirely to
                // vanilla is the correct answer to both - it is exactly the "SoM has not reached
                // this creature" case, and vanilla's AI is complete on its own.
                if (!intent.IsFresh(now))
                {
                    intent.Invalidate();
                    return;
                }

                // The player the decision is ABOUT, resolved through the stable long key. Null is
                // normal rather than an error: a creature this peer owns can be near a player whose
                // Player object lives on another client, and every branch in the act layer degrades
                // sensibly on a profile with no loaded instance.
                PlayerRegistry.TryGet(intent.PlayerId, out PlayerProfile p);

                _scratch.Reset();
                intent.RehydrateInto(_scratch);

                // ONE SHOT (2.1.0). The intent is re-applied on every UpdateAI tick until the next brain
                // pass replaces it (up to MaxAgeSeconds), but a call for help is an event, not a state.
                // Left set, it re-queued a call every frame once AllyCall had drained the last one,
                // which would bypass GroupEvaluator's cooldown entirely. Dormant until 2.1.0 because no
                // call was ever raised (the census was never taken). The scratch copy keeps it for this
                // one Apply; a call lost to an early return there is a call that did not happen, never
                // a wrong one.
                intent.Group.CallForHelp = false;

                // Alert drive, action dispatch and the ally-call enqueue, all inside Apply. It reads
                // alert state from ALL of the creature's tracks rather than from this decision -
                // vanilla's m_alerted is one bool per creature and cannot be per player, so driving
                // it from whichever track the scheduler happened to evaluate last would make a
                // creature's alert state depend on iteration order.
                BehaviorSystem.Apply(cs, in p, _scratch, dt, now);
            }
            catch (Exception ex)
            {
                Runtime.ReportFault("P_MonsterAI_UpdateAI", ex);
            }
        }
    }
}
