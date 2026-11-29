using System;
using HarmonyLib;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // THE THREE SENSE PREFIXES - AN ATOMIC INSTALL GROUP (cross-cutting rule 3)
    // =====================================================================================
    //
    // They live in one file because they must live and die together, and a reviewer who opens one
    // of them needs to see the other two. PatchInstaller installs all three or none; the reason is
    // structural and was verified against the decompile:
    //
    //   BaseAI.CanSenseTarget(Character)              L4522  -> calls the 2-arg instance overload
    //   BaseAI.CanSenseTarget(Character, bool)        L4527  -> calls the 10-arg STATIC overload
    //   BaseAI.CanSenseTarget(Transform, ... )        L4532  -> calls the STATIC CanHearTarget L4554
    //                                                           and the STATIC CanSeeTarget  L4585
    //
    // The static CanSenseTarget reaches the STATIC helpers, never the instance ones. So patching
    // the instance CanSeeTarget(Character) does NOT change what CanSenseTarget(Character) returns -
    // the three are genuinely independent, which is exactly why v1 had all three and why a partial
    // install is incoherent rather than merely incomplete: MonsterAI.FindEnemy would acquire
    // targets on SoM's model while MonsterAI.UpdateTarget retained them on vanilla's, in the same
    // frame, for the same creature.
    //
    // -------------------------------------------------------------------------------------
    // FOUR DOCTRINES, APPLIED IDENTICALLY TO ALL THREE
    // -------------------------------------------------------------------------------------
    // 1. PREFIX ONLY. NO POSTFIX TWINS. v1 registered a prefix at int.MaxValue AND a postfix at
    //    int.MinValue on each of these, re-running the identical guard chain to re-assert the
    //    identical value - purely to beat other mods to the last word. That was ~50 % of the patch
    //    layer's CPU and a genuine sort-order fight with MistsofAvalor's Priority.Last +
    //    HarmonyAfter postfix. v2 cedes the final say. Deleting the postfixes also deletes four of
    //    v1's thirteen exemption guard sites - the four that existed only to stop SoM's own postfix
    //    from stomping an exempt creature's vanilla result. No postfix, no stomp, no guard needed.
    //
    // 2. Priority.Low (200), NOT int.MaxValue. Lower priority = later. Any mod that wants to win by
    //    priority alone wins. v1's int.MaxValue actively fought every other mod on these methods.
    //    HarmonyBefore("wubarrk.shadowsofmidgard") still resolves - the Harmony id is unchanged.
    //
    // 3. __runOriginal IS HONOURED. If a higher-priority prefix already decided to skip the
    //    original, SoM touches nothing and returns immediately. v1 overwrote their __result.
    //
    // 4. "No opinion" => return true (rule 9). There is no path where SoM skips the original and
    //    writes a value it is not confident about. SenseGate returns None for exactly that case and
    //    None is the most common answer.
    //
    // -------------------------------------------------------------------------------------
    // WHY __result IS NOT INJECTED AS `ref bool` ON THE NO-OPINION PATH
    // -------------------------------------------------------------------------------------
    // It is injected, because a prefix that returns false must supply the result - but it is
    // WRITTEN only immediately before returning false. Harmony hands a prefix the default value on
    // entry, so writing it and then returning true would silently pre-seed the original's result
    // slot for every later prefix in the chain. Write it on the skip path, never on the run path.
    //
    // -------------------------------------------------------------------------------------
    // EXCEPTIONS
    // -------------------------------------------------------------------------------------
    // Hand-written try/catch, not Runtime.GuardBool - see Runtime.ReportFault for why (closure
    // allocation on a 20 Hz-per-creature path). Every catch answers true: an exception means SoM
    // does not know, and rule 9 says the original runs. An exception escaping into FindEnemy is
    // called from FixedUpdate for every loaded creature and is neither recoverable nor rate-limited.
    // =====================================================================================

    /// <summary>
    /// Prefix on <c>BaseAI.CanSeeTarget(Character)</c> (L4580). Vanilla's instance overload
    /// delegates to the 7-arg static at L4585, whose body is the model SoM's sensing package was
    /// built to agree with term for term.
    ///
    /// <c>MonsterAI.UpdateTarget</c> calls this every AI tick for the creature's current target
    /// (L5924) and ORs it with hearing to reset <c>m_timeSinceSensedTargetCreature</c> - so this is
    /// the patch that governs target RETENTION and the 30 s give-up timer, where
    /// <c>CanSenseTarget</c> governs acquisition.
    /// </summary>
    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanSeeTarget), new Type[] { typeof(Character) })]
    internal static class P_BaseAI_CanSeeTarget
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Low)]
        private static bool Prefix(BaseAI __instance, Character target, ref bool __result,
                                   bool __runOriginal)
        {
            if (!__runOriginal) return false;

            try
            {
                if (!SenseGate.TryResolve(__instance, target, out CreatureState cs, out int slot))
                    return true;

                ref Track trk = ref cs.Tracks.At(slot);

                SenseOpinion op = SenseGate.Sight(in trk, UnityEngine.Time.time,
                                                  SenseGate.MistVisionOf(cs));
                if (op == SenseOpinion.None) return true;

                __result = op == SenseOpinion.Yes;
                return false;
            }
            catch (Exception ex)
            {
                Runtime.ReportFault("P_BaseAI_CanSeeTarget", ex);
                return true;
            }
        }
    }

    /// <summary>
    /// Prefix on <c>BaseAI.CanHearTarget(Character)</c> (L4549), which delegates to the 3-arg
    /// static at L4554: a distance comparison against <c>target.GetNoiseRange()</c>, with
    /// <c>hearRange</c> clamped to 12 m when the observer is indoors (L4565).
    ///
    /// No line of sight and no mist term, so a measured positive is fully assertable - unlike
    /// sight, where a positive that skipped the original would delete vanilla's raycast.
    /// </summary>
    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanHearTarget), new Type[] { typeof(Character) })]
    internal static class P_BaseAI_CanHearTarget
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Low)]
        private static bool Prefix(BaseAI __instance, Character target, ref bool __result,
                                   bool __runOriginal)
        {
            if (!__runOriginal) return false;

            try
            {
                if (!SenseGate.TryResolve(__instance, target, out CreatureState cs, out int slot))
                    return true;

                ref Track trk = ref cs.Tracks.At(slot);

                SenseOpinion op = SenseGate.Hearing(in trk, UnityEngine.Time.time);
                if (op == SenseOpinion.None) return true;

                __result = op == SenseOpinion.Yes;
                return false;
            }
            catch (Exception ex)
            {
                Runtime.ReportFault("P_BaseAI_CanHearTarget", ex);
                return true;
            }
        }
    }

    /// <summary>
    /// Prefix on <c>BaseAI.CanSenseTarget(Character)</c> (L4522) - the acquisition path.
    /// <c>MonsterAI.FindEnemy</c> reaches it at L5206 for every candidate, which is what makes this
    /// the patch that decides WHICH creature a monster picks.
    ///
    /// v1's sticky-sense rule ("alerted implies sensed, unconditionally") is deleted. The full
    /// argument is on <see cref="SenseGate.Sense"/>; the short version is that it is cross-cutting
    /// rule 1 and it is the line that made the acceptance case - shut a door on an alerted
    /// greydwarf and lose it - impossible to pass.
    /// </summary>
    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanSenseTarget), new Type[] { typeof(Character) })]
    internal static class P_BaseAI_CanSenseTarget
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Low)]
        private static bool Prefix(BaseAI __instance, Character target, ref bool __result,
                                   bool __runOriginal)
        {
            if (!__runOriginal) return false;

            try
            {
                if (!SenseGate.TryResolve(__instance, target, out CreatureState cs, out int slot))
                    return true;

                ref Track trk = ref cs.Tracks.At(slot);

                SenseOpinion op = SenseGate.Sense(in trk, UnityEngine.Time.time,
                                                 SenseGate.MistVisionOf(cs));
                if (op == SenseOpinion.None) return true;

                __result = op == SenseOpinion.Yes;
                return false;
            }
            catch (Exception ex)
            {
                Runtime.ReportFault("P_BaseAI_CanSenseTarget", ex);
                return true;
            }
        }
    }
}
