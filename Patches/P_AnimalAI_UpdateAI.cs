using System;
using HarmonyLib;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// =====================================================================================
    /// THE ANIMAL HALF OF THE ACT LAYER. IT IS DELIBERATELY TINY.
    /// =====================================================================================
    ///
    /// <c>MonsterAI</c> gets a 260-line vanilla brain wrapped in a full behaviour system - alert
    /// drive, target hand-off, movement strategies, ally calls. <c>AnimalAI</c> is 95 lines
    /// (decompile L3715-3809) and does exactly one thing: if it has a target it flees from it,
    /// otherwise it wanders. There is no target to hand over, no ally to call, no attack to
    /// suppress and no search to pace. Trying to drive an animal with the monster act layer would
    /// be inventing behaviour vanilla does not have.
    ///
    /// So SoM's contribution to an animal is the SENSING GATE, and that is already delivered by
    /// the three <c>BaseAI</c> sense prefixes the moment the creature has a registry record -
    /// <c>AnimalAI</c> routes through <c>CanSenseTarget</c> twice per tick, once inside
    /// <c>FindEnemy</c> to acquire (L5206) and once directly to retain and alert (L3769). Nothing
    /// in this file is needed for a deer to stop noticing a crouching player.
    ///
    /// -------------------------------------------------------------------------------------
    /// WHAT THIS FILE IS FOR: THE FOUR-SECOND TAIL
    /// -------------------------------------------------------------------------------------
    /// Vanilla's calm-down is a timer, not a re-check (L3780-3788):
    ///
    ///     if (IsAlerted()) {
    ///         m_inDangerTimer += dt;
    ///         if (m_inDangerTimer &gt; m_timeToSafe) { m_target = null; SetAlerted(false); }
    ///     }
    ///
    /// with <c>m_timeToSafe</c> defaulting to 4 s (L3723), and any successful sense re-zeroing it
    /// through <c>AnimalAI.SetAlerted</c> (L3805). So the instant SoM says "this animal cannot
    /// sense you", the animal still runs for four more seconds - and because <c>Flee</c> is
    /// unconditional given a target (L3789, no range test and no line-of-sight test), those four
    /// seconds are spent sprinting away from a player it has no idea is there.
    ///
    /// In a stealth mod that is the whole experience. You break line of sight, the model correctly
    /// says the deer has lost you, and the deer keeps bolting anyway. This prefix nulls
    /// <c>m_target</c> as soon as SoM is confident, which drops vanilla straight into its
    /// <c>IdleMovement</c> branch on the same tick.
    ///
    /// -------------------------------------------------------------------------------------
    /// IT ONLY EVER CLEARS. IT NEVER SETS A TARGET.
    /// -------------------------------------------------------------------------------------
    /// Cross-cutting rule 8, and it is not a formality here. Clearing a target is strictly LESS
    /// perception than vanilla would have had, so the worst case of a wrong clear is an animal
    /// that is easier to sneak past. Setting one would be SoM inventing an awareness vanilla never
    /// granted, and it would also fight <c>FindEnemy</c>, which re-acquires within two seconds
    /// anyway (L3755) - so it would be both wrong and pointless.
    ///
    /// The corollary is that this patch cannot break anything vanilla does. Every path through it
    /// either writes null to one private field or does nothing at all.
    ///
    /// -------------------------------------------------------------------------------------
    /// A PREFIX, NOT A POSTFIX, AND THAT IS THE OPPOSITE OF THE MonsterAI PATCH
    /// -------------------------------------------------------------------------------------
    /// <c>P_MonsterAI_UpdateAI</c> is a postfix because it acts on a decision the scheduler made
    /// earlier and vanilla's own body is what it is correcting. Here the intervention has to land
    /// BEFORE vanilla reads <c>m_target</c>, because vanilla issues the movement call inside
    /// <c>UpdateAI</c> itself (L3789/L3796) - a postfix would run after <c>Flee</c> had already
    /// steered the animal for this tick, and the clear would take effect one tick late, forever.
    ///
    /// It does NOT skip the original. <c>__runOriginal</c> is never written and the method returns
    /// void: vanilla runs in full, every tick, and simply finds a null target when SoM has
    /// decided there should be one. Suppressing <c>AnimalAI.UpdateAI</c> outright would also
    /// suppress the fire-avoidance branch (L3749), the dead-target cleanup (L3763) and the ZDO
    /// target-info write (L3770), none of which are SoM's business.
    /// </summary>
    [HarmonyPatch(typeof(AnimalAI), nameof(AnimalAI.UpdateAI), new Type[] { typeof(float) })]
    internal static class P_AnimalAI_UpdateAI
    {
        /// <summary>Animals whose target SoM has cleared, since the last <see cref="Clear"/>.
        /// Diagnostic; read by the debug summary.</summary>
        internal static long TargetsCleared { get; private set; }

        /// <summary>Ticks that reached the confidence test and declined to clear. The ratio of
        /// this to <see cref="TargetsCleared"/> is what tells you whether the gate is too tight
        /// or too loose.</summary>
        internal static long Declined { get; private set; }

        [HarmonyPrefix]
        [HarmonyPriority(Priority.Low)]
        private static void Prefix(AnimalAI __instance)
        {
            try
            {
                if (!Runtime.Perceiving) return;
                if (__instance == null) return;

                // Vanilla's own owner gate is the first thing base.UpdateAI does (L4112-4118), and
                // a non-owner's m_target is overwritten from replication anyway. cs.Drivable
                // repeats the ownership test, but reading the field before the record lookup is
                // cheaper on the common remote-creature case.
                Character target = __instance.m_target;
                if (target == null) return;

                if (!CreatureRegistry.TryGet(__instance, out CreatureState cs) || cs == null) return;

                // Retired, not owned by this peer, exempt, no track table, dead, or an invalid
                // view. Same single question the monster postfix asks, and for the same reason.
                if (!cs.Drivable) return;

                // THE EXEMPTION FLAG, live. cs.Drivable tested the cached copy; this closes the
                // up-to-one-second window in which a sibling mod has just claimed the creature.
                // Worth a ZDO read here because this is the site that changes what somebody else's
                // creature does.
                if (StealthExemption.IsExempt(__instance)) return;

                // Only ever a player. An animal fleeing a wolf is vanilla's business and SoM holds
                // no track on that pair - the registry is creature-to-PLAYER only, so a non-player
                // target has no record to reason from and must be left exactly alone.
                Player player = target as Player;
                if (player == null) return;

                long playerId = PlayerRegistry.IdOf(player);
                if (playerId == 0L) return;

                TrackTable tracks = cs.Tracks;
                if (tracks == null || !tracks.TryGet(playerId, out int slot)) return;

                ref Track trk = ref tracks.At(slot);

                // NEVER MEASURED IS NOT THE SAME AS MEASURED-AND-NEGATIVE.
                //
                // A track with no evaluation stamp carries no opinion at all, and rule 9 says a
                // consumer with no opinion lets vanilla answer. Clearing here would be SoM
                // asserting "cannot sense" from the absence of a measurement - which on a busy
                // frame, or on the first tick after a creature spawns, is every animal on screen.
                if (trk.LastEvalTime <= 0f) return;

                float now = Time.time;

                // THE ANSWER HORIZON, and it is the same one the sense patches use. A NEGATIVE
                // answer never expires - "SoM says this creature cannot sense you" is always less
                // perception than vanilla and is therefore always safe to assert however old it
                // is - but this is not asserting the negative, it is ACTING on it, and acting on a
                // measurement the scheduler has not refreshed inside AnswerExpirySeconds means
                // acting on something that may simply not have been looked at. Budget.PositiveIs-
                // Trustworthy is the wrong test for that; freshness is.
                if (now - trk.LastEvalTime > Budget.AnswerExpirySeconds) { Declined++; return; }

                // The three-part definition of "this animal has lost you", and all three have to
                // hold. CanSee and CanHear are the sense results the prefixes serve to vanilla, so
                // clearing while either is up would put SoM's act layer at odds with SoM's own
                // sense answers on the same tick. Detection is the integrated ramp: a creature
                // mid-ramp has not lost you, it is losing you, and cutting the tail there would
                // make a partial detection indistinguishable from none.
                if (trk.CanSee || trk.CanHear) { Declined++; return; }
                if (trk.Detection > 0f) { Declined++; return; }

                // Above Suspicious, leave it. An animal that vanilla has escalated - most often
                // because the player HIT it, which sets alerted with no sense call at all
                // (AnimalAI.OnDamaged, L3737) - is not a creature that has merely lost sight of
                // someone, and dropping its target would be SoM undoing a reaction it never made.
                if (trk.State > VanillaAlertness.Suspicious) { Declined++; return; }

                // The clear. One private field, on a creature this peer owns.
                //
                // m_inDangerTimer is deliberately NOT touched. Vanilla's next tick finds a null
                // target, skips the SetAlerted(true) at L3773, runs its own calm-down block and
                // calls SetAlerted(false) itself - so the alert comes down through vanilla's own
                // path, with vanilla's own ZDO write and animator transition, rather than through
                // a second SoM writer racing it. AlertDriver stays out of this for the same reason
                // (see CreatureState.SupportsTargeting).
                __instance.m_target = null;
                TargetsCleared++;

                StealthDebugger.LogTargetChange(__instance, ZDOID.None);
            }
            catch (Exception ex)
            {
                Runtime.ReportFault("P_AnimalAI_UpdateAI", ex);
            }
        }

        /// <summary>Drops the session counters. Teardown and world unload only.</summary>
        internal static void Clear()
        {
            TargetsCleared = 0;
            Declined = 0;
        }

        /// <summary>One line for the debug overlay and for bug reports. Allocates.</summary>
        internal static string DebugSummary()
        {
            return $"[SoM][AnimalAI] targets cleared={TargetsCleared} declined={Declined}";
        }
    }
}
