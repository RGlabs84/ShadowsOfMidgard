using System;
using HarmonyLib;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Prefix on <c>Humanoid.StartAttack(Character, bool)</c> (L13066) that refuses a swing at a
    /// player the creature has not actually noticed.
    ///
    /// =====================================================================================
    /// THE PARAMETER NAME TRAP. THIS IS WHY ONLY __instance IS INJECTED.
    /// =====================================================================================
    ///     Character.StartAttack(Character target, bool charge)            L9673   (a stub, returns false)
    ///     Humanoid.StartAttack (Character target, bool secondaryAttack)   L13066  (the real one)
    ///
    /// The final bool has a DIFFERENT NAME on the two types. Harmony binds injected parameters by
    /// name, so a patch written against <c>bool charge</c> and applied to <c>Humanoid</c> throws at
    /// patch time - and a patch that throws at install time takes the whole mod down with it. The
    /// argument-type array pins the overload; injecting neither named parameter means a future
    /// rename cannot break the binding either. v1 declared no type array at all, so one added
    /// overload in Valheim 1.0 would have thrown <c>AmbiguousMatchException</c> out of
    /// <c>PatchAll</c> and silently deleted the entire mod.
    ///
    /// =====================================================================================
    /// THIS IS NOW BELT AND BRACES, AND IT IS DELIBERATELY NARROW
    /// =====================================================================================
    /// With <see cref="AlertDriver"/> writing the REAL <c>m_alerted</c> and the per-target
    /// <c>CanSeeTarget</c> prefix answering honestly, vanilla's own attack gate
    /// (<c>num3 &amp;&amp; canSeeTarget &amp;&amp; IsAlerted()</c>) already refuses the swing in
    /// every case this patch would. That was NOT true in v1, where <c>IsAlerted()</c> was faked and
    /// vanilla's gate was therefore reading SoM's lie - which is precisely why v1 needed a broad
    /// block here and why the block had to be so aggressive.
    ///
    /// So the surviving job is small: catch the window between SoM deciding a player is unnoticed
    /// and the alert state having propagated. Narrowing it is also a compat win - MistsofAvalor
    /// patches this same method at <c>Priority.First</c> with <c>HarmonyBefore</c>, and its exempt
    /// mobs now bail here in one flag test.
    ///
    /// TWO v1 BEHAVIOURS ARE DELIBERATELY NOT CARRIED OVER:
    ///
    ///   * v1 returned FALSE - blocking every attack forever - when the creature had no
    ///     <c>MonsterAI</c>. That silently disarmed every non-MonsterAI attacker in the game to
    ///     express "SoM has no opinion here". No opinion means run the original (rule 9).
    ///
    ///   * v1 called <c>StealthBrain.Evaluate</c> inline when no cached decision existed - a full
    ///     sensing pass, with raycasts, from inside an attack call, outside the budget entirely.
    ///     v2 has no such path: no track, no measurement, no opinion.
    /// </summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack),
                  new Type[] { typeof(Character), typeof(bool) })]
    internal static class P_Humanoid_StartAttack
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Low)]
        private static bool Prefix(Humanoid __instance, bool __runOriginal)
        {
            if (!__runOriginal) return false;

            try
            {
                if (!Runtime.Perceiving) return true;
                if (__instance == null) return true;

                // Players swing when the player says so.
                if (__instance.IsPlayer()) return true;

                if (!CreatureRegistry.TryGet(__instance, out CreatureState cs) || cs == null) return true;
                if (!cs.Drivable) return true;

                // THE EXEMPTION FLAG. Another mod's creature is another mod's business, and
                // refusing its attacks is the most visible way to get that wrong.
                if (cs.IsExempt || StealthExemption.IsExempt(cs.Ai)) return true;

                if (__instance.IsDead() || __instance.IsTamed()) return true;

                // Whatever the creature is actually swinging at, read from vanilla - never
                // Player.m_localPlayer, which is null on a dedicated server and would make this
                // patch inert exactly where the AI actually runs.
                MonsterAI monster = cs.Monster;
                if (monster == null) return true;

                Character target = monster.GetTargetCreature();
                if (target == null || !target.IsPlayer()) return true;

                // Not a player SoM can identify, or one it holds no track for: no measurement, no
                // opinion, vanilla decides.
                long playerId = PlayerRegistry.IdOf(target as Player);
                if (playerId == 0L) return true;

                TrackTable tracks = cs.Tracks;
                if (tracks == null || !tracks.TryGet(playerId, out int slot)) return true;

                ref Track trk = ref tracks.At(slot);

                // Never evaluated, so its pristine Unaware is an absence of measurement rather than
                // a measurement of absence. Blocking on it would disarm a creature purely because
                // the scheduler had not reached it yet.
                if (!SenseGate.Measured(in trk)) return true;

                // Stale. The same trust horizon the sense patches use: SoM will suppress sight from
                // a stale track (strictly less perception, always safe) but will not take an ACTION
                // on one, because refusing a swing is a stronger claim than declining to assert one.
                if (!Budget.PositiveIsTrustworthy(in trk, Time.time)) return true;

                // The creature has noticed this player. Vanilla's own gate governs from here -
                // range, cooldown, weapon choice, m_aiAttackInterval. SoM does not pace attacks.
                if (trk.State >= VanillaAlertness.Alerted) return true;

                StealthDebugger.LogCombatBlock(cs.Creature, "track below Alerted");
                return false;
            }
            catch (Exception ex)
            {
                Runtime.ReportFault("P_Humanoid_StartAttack", ex);
                return true;
            }
        }
    }
}
