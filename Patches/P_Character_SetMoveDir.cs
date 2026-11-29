using HarmonyLib;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Prefix on <c>Character.SetMoveDir(Vector3)</c> (L9501, body <c>m_moveDir = dir;</c>) that
    /// slows a creature which is SEARCHING rather than chasing - and, since the flee rework, one
    /// that is FLEEING (FleeSpeedFactor, same mechanism, same floor, own knob).
    ///
    /// =====================================================================================
    /// THE CLASS NAME v1 GAVE THIS WAS A LIE AND IT MATTERED
    /// =====================================================================================
    /// v1 called the file <c>BaseAI_SetMoveDir_Patch</c>. There is no <c>SetMoveDir</c> on
    /// <c>BaseAI</c> - the attribute targeted <c>Character</c> all along. The name is corrected here
    /// because a patch filed under the wrong class is a patch nobody audits against the right one.
    ///
    /// =====================================================================================
    /// IT NEVER SKIPS THE ORIGINAL. IT MUTATES ONE ARGUMENT.
    /// =====================================================================================
    /// The return is unconditionally <c>true</c>: vanilla runs, with a <c>dir</c> this prefix may
    /// have shortened. That is why <c>__runOriginal</c> is not consulted - there is no result to
    /// contend over and nothing to skip, so a higher-priority prefix that decided to skip the
    /// original still gets its way and SoM's scaling simply has no effect. It is also why the
    /// priority is <c>Priority.Last</c>: SoM wants to scale whatever every other mod finally
    /// settled on, not to have its scaling overwritten by one of them.
    ///
    /// =====================================================================================
    /// THE 0.1 FLOOR IS NOT A MAGIC NUMBER - IT IS A GAIT THRESHOLD
    /// =====================================================================================
    /// <c>BaseAI.CheckRun</c> drops a creature out of its run gait, and therefore off
    /// <c>m_runSpeed</c> onto <c>m_walkSpeed</c>, below a move-direction magnitude of 0.1. Scaling
    /// straight through that boundary applies a SECOND, unintended slowdown on top of this one, so a
    /// creature asked to search at 0.5x would actually search at roughly 0.5x of walk. Carried over
    /// from v1 verbatim, including the condition that it only applies when vanilla was already
    /// asking for a runnable magnitude.
    ///
    /// =====================================================================================
    /// SearchSpeedFactor IS APPLIED IN EXACTLY ONE PLACE. THIS ONE.
    /// =====================================================================================
    /// <see cref="BehaviorSystem.MoveToPathed"/>'s remarks spell out the hazard: v1's two movement
    /// consumers were disjoint by construction, because the search path went through
    /// <c>MoveToPathed</c> (which ignores <c>MovementDirective.Speed</c>) while the only consumer
    /// that multiplied by <c>Speed</c> was the flee branch, which is never Search/Investigate. If
    /// anything else ever also multiplies by the factor, a non-default configuration compounds to
    /// factor-squared - and it is invisible at the default, because 0.5 is what v1 hardcoded.
    /// KEEP THE DISJOINTNESS.
    /// </summary>
    [HarmonyPatch(typeof(Character), nameof(Character.SetMoveDir), new System.Type[] { typeof(Vector3) })]
    internal static class P_Character_SetMoveDir
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(Character __instance, ref Vector3 dir)
        {
            try
            {
                if (!Runtime.Perceiving) return;
                if (__instance == null) return;

                // Players steer themselves. This is the first test because SetMoveDir is called for
                // every moving Character every frame, and the local player is the one the mod's user
                // would notice being slowed.
                if (__instance.IsPlayer()) return;

                // Cheap magnitude rejection before the registry probe: a stationary creature is the
                // common case and there is nothing to scale.
                float magnitude = dir.magnitude;
                if (magnitude <= 0.001f) return;

                if (!CreatureRegistry.TryGet(__instance, out CreatureState cs) || cs == null) return;
                if (!cs.Drivable) return;

                // THE EXEMPTION FLAG. v1 checked it here through the BaseAI overload; kept, because
                // this patch physically changes how another mod's creature moves.
                if (cs.IsExempt || StealthExemption.IsExempt(cs.Ai)) return;

                if (__instance.IsDead() || __instance.IsTamed()) return;

                // NOTHING EXECUTES A SEARCH FOR AN ANIMAL, SO NOTHING MAY SLOW ONE FOR IT.
                //
                // The intent is captured for every creature the brain evaluates, but it is
                // consumed by the MonsterAI.UpdateAI postfix - and an AnimalAI never reaches that
                // postfix. When animals were admitted to the registry in 2.0.1 this patch would
                // therefore have read a Search intent that no driver was acting on and physically
                // halved a deer's speed on the strength of it: a creature moving at half pace for
                // no visible reason and no code anywhere doing the searching.
                //
                // The gate is "is SoM actually driving this creature's behaviour", which is what
                // the surrounding code already assumed and never said. P_AnimalAI_UpdateAI drives
                // animals through vanilla's own flee logic and produces no Search, so the honest
                // answer here is simply to leave them alone.
                if (!cs.SupportsTargeting) return;

                // Only while SoM believes the creature is searching. Reading the live intent rather
                // than a projection: the intent is what the act layer is currently driving, so the
                // two cannot disagree about whether this creature is searching right now.
                ref StealthIntent intent = ref cs.Intent;
                if (!intent.IsFresh(Time.time)) return;

                // TWO ACTION FAMILIES, TWO KNOBS, ONE APPLICATION SITE. Search/Investigate scale by
                // SearchSpeedFactor as they always did. Flee/StrategicRetreat scale by
                // FleeSpeedFactor: the act layer routes a flee through vanilla's own
                // BaseAI.Flee -> MoveTo -> MoveTowards, whose SetMoveDir call lands right here, so
                // this prefix throttles the retreat exactly as it throttles a search - and the
                // disjointness rule in the header holds for BOTH factors, because nothing else
                // multiplies by either. (Bosses and BWH sub-bosses never carry a flee intent at
                // all - FleeEvaluator.IsFleePermitted refuses them - so this cannot slow a boss.)
                StealthConfigModel cfg = SOMConfig.Active;
                float factor;
                if (intent.Action == AIBehaviorAction.Search ||
                    intent.Action == AIBehaviorAction.Investigate)
                {
                    factor = cfg != null ? cfg.SearchSpeedFactor : 0.5f;
                }
                else if (intent.Action == AIBehaviorAction.Flee ||
                         intent.Action == AIBehaviorAction.StrategicRetreat)
                {
                    factor = cfg != null ? cfg.FleeSpeedFactor : 0.6f;
                }
                else return;

                // A factor at or above 1 is not a slowdown; leaving early keeps the vector bit-exact
                // rather than round-tripping it through a normalise and a multiply.
                if (factor >= 1f) return;
                if (factor < 0f) factor = 0f;

                float scaled = magnitude * factor;

                // The gait floor. See the header.
                if (magnitude >= 0.1f && scaled < 0.1f) scaled = 0.1f;

                dir = dir / magnitude * scaled;
            }
            catch (System.Exception ex)
            {
                Runtime.ReportFault("P_Character_SetMoveDir", ex);
            }
        }
    }
}
