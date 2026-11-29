using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // THE PATCH INSTALLER
    // =====================================================================================
    //
    // Its acceptance criterion is one sentence, from the plan: "With SoM inert (Runtime.Active =
    // false), the game is byte-for-byte vanilla." Everything below serves that.
    //
    // -------------------------------------------------------------------------------------
    // NO PatchAll. NOT EVEN ONCE.
    // -------------------------------------------------------------------------------------
    // Harmony's PatchAll walks every type in the assembly and applies whatever it finds. Three
    // things follow, all of them bad:
    //
    //   * One unresolvable target throws, and the throw escapes mid-sweep. Some patches are already
    //     installed and some are not, and which is which depends on reflection ordering. SoM would
    //     be half-installed - the exact state cross-cutting rule 3 says is incoherent.
    //   * It cannot express an atomic group. The three sense patches must go on together or not at
    //     all, and PatchAll has no vocabulary for that.
    //   * It applies patches SoM decided at runtime it should NOT apply, because the capability
    //     probe's answer is not visible to an attribute.
    //
    // So: an explicit list, each entry probed first, the sense group gated as a unit, and each
    // install wrapped so that a single failure disables that one patch rather than the mod.
    //
    // -------------------------------------------------------------------------------------
    // THE ORDER OF OPERATIONS AT STARTUP
    // -------------------------------------------------------------------------------------
    //   1. VanillaBind.Probe()          - already run by the plugin, before this is called.
    //   2. PatchLayerInstallable?       - if not, install NOTHING and stay a read-only mod.
    //   3. Install, one target at a time, atomic group honoured.
    //   4. Wire the scheduler's Act and Publish seams - LAST, so a scheduler tick that races the
    //      install finds either no handlers or a complete patch layer, never half of one.
    // =====================================================================================

    /// <summary>
    /// Installs and removes SoM's Harmony patches, and wires the scheduler's act and replication
    /// seams. Idempotent in both directions. Never throws.
    /// </summary>
    public static class PatchInstaller
    {
        /// <summary>
        /// The Harmony id. FROZEN - it is external contract. MistsofAvalor and DvergrAllies carry
        /// <c>HarmonyBefore("wubarrk.shadowsofmidgard")</c> / <c>HarmonyAfter(...)</c> attributes
        /// compiled into shipped builds that cannot be recompiled; renaming this silently drops
        /// those ordering edges and the sort order becomes whatever Harmony happens to pick.
        /// </summary>
        public const string HarmonyId = ShadowsOfMidgard.ModGUID;

        private static Harmony _harmony;

        /// <summary>True once <see cref="Install"/> has run to completion, whether or not it
        /// actually applied anything.</summary>
        public static bool Installed { get; private set; }

        /// <summary>How many patch classes went on.</summary>
        public static int AppliedCount { get; private set; }

        /// <summary>How many were skipped or failed. Non-zero is not fatal by itself - the sense
        /// group being absent is, and that is decided by the gate, not by this count.</summary>
        public static int SkippedCount { get; private set; }

        private static readonly List<string> _applied = new List<string>(12);
        private static readonly List<string> _skipped = new List<string>(12);

        // =============================================================================
        // INSTALL
        // =============================================================================

        /// <summary>
        /// Applies the patch layer. Call once from plugin <c>Awake</c>, AFTER
        /// <see cref="VanillaBind.Probe"/> and after <see cref="SOMConfig.Init"/>.
        ///
        /// Returns true if the perception patches are live. False means SoM loaded as a read-only
        /// mod: its compat surfaces still answer, its config still binds, and the game runs vanilla.
        /// That is a supported state, not a failure to recover from.
        /// </summary>
        public static bool Install()
        {
            if (Installed) return AppliedCount > 0;
            Installed = true;

            try
            {
                if (!VanillaBind.Probed)
                {
                    // Refusing rather than probing here on the caller's behalf: the probe logs a
                    // 27-row table and trips Runtime.Degrade, and a layer that silently repairs its
                    // caller's ordering mistake hides the mistake.
                    Runtime.Degrade("PatchInstaller.Install() was called before VanillaBind.Probe(); " +
                                    "no capability table exists, so no patch can be shown to be safe");
                    return false;
                }

                if (!VanillaBind.PatchLayerInstallable)
                {
                    // Probe() has already logged the failing rows, their impact and their
                    // consequence, and has already tripped Degrade with the specific gate that
                    // failed. One line here, at warning, so the decision is visible next to the
                    // table rather than only inferable from it.
                    ShadowsOfMidgard.Log?.LogWarning(
                        "[SoM/Patches] capability gates refused the patch layer. SoM is loaded but " +
                        "will not override perception; the game runs vanilla. See the capability " +
                        "table above for which member changed.");
                    return false;
                }

                _harmony = new Harmony(HarmonyId);

                // ---- THE ATOMIC SENSE GROUP (cross-cutting rule 3, facts §2.7).
                //
                // CanSenseTarget reaches the STATIC helpers, not the instance ones, so these three
                // are independent methods and a partial install leaves FindEnemy acquiring targets
                // on one perception model while UpdateTarget retains them on another - in the same
                // frame, for the same creature. The gate has already confirmed all six vanilla
                // members are present; this confirms all three patches actually went on, and rolls
                // the group back if any did not.
                bool senseOk =
                    Apply(typeof(P_BaseAI_CanSeeTarget)) &
                    Apply(typeof(P_BaseAI_CanHearTarget)) &
                    Apply(typeof(P_BaseAI_CanSenseTarget));

                if (!senseOk)
                {
                    ShadowsOfMidgard.Log?.LogError(
                        "[SoM/Patches] the sense patch group is atomic and one of its three members " +
                        "failed to install. Rolling the whole layer back rather than running two " +
                        "perception models on one creature.");
                    Uninstall();
                    Runtime.Degrade("a member of the atomic sense patch group failed to install");
                    return false;
                }

                // ---- Everything else is independent. A failure here costs one feature and is
                // logged; it does not take the layer down, because none of these can produce
                // MORE perception than vanilla by being absent.
                Apply(typeof(P_MonsterAI_UpdateAI));      // decision -> vanilla AI
                Apply(typeof(P_AnimalAI_UpdateAI));       // animals: drop a lost target on the tick

                // NOT part of the sense group, although the animal feature depends on that group
                // to mean anything. If this one fails to install, animals keep SoM's sensing - the
                // BaseAI prefixes are what deliver that - and simply take vanilla's full four
                // seconds to calm down instead of dropping the target immediately. That is a
                // degraded feature, not a wrong one, and it perceives no more than vanilla.

                Apply(typeof(P_Humanoid_StartAttack));    // the narrow attack gate
                Apply(typeof(P_Character_SetMoveDir));    // search-pace scaling
                Apply(typeof(P_BaseAI_Awake));            // registration + damage hook
                Apply(typeof(P_BaseAI_OnDestroy));        // deregistration
                Apply(typeof(P_Player_OnSpawned));        // roster latency + late armour scan
                Apply(typeof(P_ZNetScene_Awake));         // early armour scan

                // Skill-scaled sneak speed (2.1.0). A movement feature, so it has its own gate
                // rather than one in PatchLayerInstallable; a refusal costs this one feature.
                if (VanillaBind.SneakSpeedAvailable)
                    Apply(typeof(P_Character_UpdateWalking));
                else
                    ShadowsOfMidgard.Log?.LogWarning(
                        "[SoM/Patches] skill-scaled sneak speed is off: a walking-code member it needs " +
                        "is missing (see the capability table above).");

                // ---- The seams. LAST, and deliberately so: the scheduler runs from the plugin's
                // Update and can tick between any two lines above. With the handlers null it is a
                // complete, correct sensing driver that performs no actions - which is exactly the
                // inert state the acceptance criterion wants - so wiring them at the end means a
                // racing tick sees either no act layer or a fully installed one.
                Scheduler.Act = OnDecision;
                Scheduler.Publish = OnPublish;

                // ---------------------------------------------------------------------
                // ONE LINE ON SUCCESS. THE LIST ONLY WHEN IT MEANS SOMETHING.
                // ---------------------------------------------------------------------
                // Ten rows that all say ok tell a reader nothing the count does not, and the
                // matching capability table next to it had already trained people to skim past
                // both. So: the roll call prints when something FAILED (never suppressible - the
                // set of what went on beside what did not is the diagnostic), or when
                // ShowPatchSaga explicitly asks for it. Otherwise, the count and the Harmony id,
                // which is what a bug report actually needs.
                //
                // Individual failures are logged at error level by Apply() as they happen, so this
                // gate can never hide one. Same policy, same words, as VanillaBind.Probe.
                bool verbose = SOMConfig.ShowPatchSaga != null && SOMConfig.ShowPatchSaga.Value;

                if (SkippedCount > 0 || verbose)
                {
                    ShadowsOfMidgard.Log?.LogInfo(Report());
                }
                else
                {
                    ShadowsOfMidgard.Log?.LogInfo(
                        $"[SoM/Patches] {AppliedCount} applied, none failed. id={HarmonyId} " +
                        "(Set ShowPatchSaga to list them.)");
                }

                return AppliedCount > 0;
            }
            catch (Exception ex)
            {
                ShadowsOfMidgard.Log?.LogError($"[SoM/Patches] install failed: {ex}");
                Uninstall();
                Runtime.Degrade("the patch installer threw: " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Applies one annotated patch class through its own class processor, so a failure is
        /// attributable to that class and cannot leave a neighbour half-applied.
        /// </summary>
        private static bool Apply(Type patchClass)
        {
            string name = patchClass.Name;

            try
            {
                _harmony.CreateClassProcessor(patchClass).Patch();
                _applied.Add(name);
                AppliedCount++;
                return true;
            }
            catch (Exception ex)
            {
                _skipped.Add(name + " (" + ex.GetType().Name + ": " + ex.Message + ")");
                SkippedCount++;
                ShadowsOfMidgard.Log?.LogError($"[SoM/Patches] {name} failed to install: {ex}");
                return false;
            }
        }

        // =============================================================================
        // UNINSTALL
        // =============================================================================

        /// <summary>
        /// Removes every patch this instance applied and unwires the seams. Idempotent, and safe to
        /// call when nothing was ever installed.
        ///
        /// SEAMS FIRST, PATCHES SECOND. A patch body that fires during teardown must find no act
        /// handler rather than an act handler reaching into registries the plugin is in the middle
        /// of clearing.
        ///
        /// <c>UnpatchSelf</c> removes only patches owned by this Harmony id, so another mod's
        /// patches on the same methods survive - which is why the id must never be shared.
        /// </summary>
        public static void Uninstall()
        {
            Scheduler.Act = null;
            Scheduler.Publish = null;

            try
            {
                _harmony?.UnpatchSelf();
            }
            catch (Exception ex)
            {
                ShadowsOfMidgard.Log?.LogWarning($"[SoM/Patches] unpatch failed: {ex}");
            }

            _harmony = null;
            Installed = false;
            AppliedCount = 0;
            SkippedCount = 0;
            _applied.Clear();
            _skipped.Clear();
        }

        // =============================================================================
        // THE SCHEDULER SEAMS
        // =============================================================================

        /// <summary>
        /// The act seam. Called once per (creature, player) pair, immediately after the brain has
        /// produced a decision.
        ///
        /// IT DOES NOT DRIVE ANYTHING. It captures. The driving happens in the
        /// <c>MonsterAI.UpdateAI</c> postfix, for the reasons on <see cref="BehaviorSystem"/> -
        /// <c>m_moveDir</c> is vanilla's to write during its own AI tick, and <c>MoveTo</c> advances
        /// the pathfinder by a delta only that tick knows.
        ///
        /// WHICH OF A CREATURE'S DECISIONS SURVIVES. A creature near three players produces three
        /// decisions in one pass, and vanilla can act on exactly one. The winner is the highest
        /// detection - the player the creature is most aware of, which is the same track
        /// <c>TrackTable.TryGetBest</c> would pick and the one every other layer treats as the
        /// creature's aggregate. The comparison is scoped to the CURRENT pass by tick equality, so
        /// the first decision of a new pass always replaces the previous pass's winner rather than
        /// having to beat it - otherwise a creature whose best track went quiet would keep acting on
        /// a stale high-detection decision until the intent aged out.
        ///
        /// Allocation: none. Nothing is retained - <paramref name="decision"/> is copied by value
        /// into the record's inline struct and the reference is dropped before returning, which is
        /// the contract the delegate's own documentation states.
        /// </summary>
        private static void OnDecision(CreatureState cs, ref Track trk, PlayerProfile player,
                                       in Directives dir, StealthDecision decision, bool decided,
                                       float now)
        {
            try
            {
                if (cs == null) return;

                // No opinion about this pair. The decision object is pristine rather than wrong, so
                // there is nothing to capture and nothing to invalidate - a sibling track may still
                // have a real opinion about this same creature in this same pass.
                if (!decided || decision == null) return;

                if (player == null || player.PlayerId == 0L) return;

                long tick = Scheduler.TicksRun;
                ref StealthIntent intent = ref cs.Intent;

                // A new pass, or nothing held: take it unconditionally. Otherwise it must beat the
                // sibling already captured in this same pass.
                bool samePass = intent.Valid && intent.CapturedTick == tick;
                // A CALL FOR HELP SURVIVES THE CHOICE (2.1.0). GroupEvaluator's deadline is per creature,
                // so only ONE of this pass's decisions can carry the call, and it need not be the one with
                // the highest detection. Keep it whichever decision wins, or the call is lost and its
                // cooldown spent for nothing.
                if (samePass && decision.DetectionLevel <= intent.Detection)
                {
                    if (decision.GroupBehavior.CallForHelp && !intent.Group.CallForHelp)
                        intent.Group = decision.GroupBehavior;
                    return;
                }
                GroupBehavior heldCall = samePass && intent.Group.CallForHelp ? intent.Group : default(GroupBehavior);
                intent.CaptureFrom(decision, player.PlayerId, now, tick);
                if (heldCall.CallForHelp && !intent.Group.CallForHelp) intent.Group = heldCall;
            }
            catch (Exception ex)
            {
                Runtime.ReportFault("PatchInstaller.OnDecision", ex);
            }
        }

        /// <summary>
        /// The replication seam. Called once per creature after every one of its tracks is final -
        /// the point at which the aggregate state can be gated on real change.
        ///
        /// Thin by design: <see cref="TrackDigest.Replicate"/> owns the ownership test, the delta
        /// gate, the rate floor and the ack. Re-deciding any of that here would be a second
        /// implementation of a policy that exists to be decided once.
        ///
        /// REPLICATE, NOT PUBLISH. Through 1.9.9 this called <c>Publish</c> directly, which is only
        /// the digest half. <c>Acknowledge</c> is the other half and nothing else in the mod calls
        /// it, so <see cref="SoMKeys.Ack"/> was never written on any creature in any session - and
        /// the ack is precisely what tells MistsofAvalor and DvergrAllies that SoM reached a
        /// creature at all. A consumer reading 0 concludes SoM is absent, which is the silent
        /// failure that channel exists to eliminate. The two must go together and the order matters:
        /// Acknowledge runs first and unconditionally of the digest gate, because the ack answers
        /// "did SoM reach this creature" even for a creature SoM stood aside from and will never
        /// publish a digest for.
        /// </summary>
        private static void OnPublish(CreatureState cs, in Directives dir, float now)
        {
            try
            {
                if (cs == null) return;
                TrackDigest.Replicate(cs, now);
            }
            catch (Exception ex)
            {
                Runtime.ReportFault("PatchInstaller.OnPublish", ex);
            }
        }

        // =============================================================================
        // REPORTING
        // =============================================================================

        /// <summary>A one-shot summary of what went on and what did not. Allocates; startup only.</summary>
        public static string Report()
        {
            var sb = new StringBuilder(512);
            sb.Append("[SoM/Patches] ").Append(AppliedCount).Append(" applied");
            if (SkippedCount > 0) sb.Append(", ").Append(SkippedCount).Append(" FAILED");
            sb.Append(". id=").Append(HarmonyId);

            for (int i = 0; i < _applied.Count; i++)
                sb.AppendLine().Append("  ok     ").Append(_applied[i]);

            for (int i = 0; i < _skipped.Count; i++)
                sb.AppendLine().Append("  FAILED ").Append(_skipped[i]);

            return sb.ToString();
        }

        /// <summary>One line for the debug overlay.</summary>
        public static string DebugSummary()
            => $"[SoM/Patches] installed={Installed} applied={AppliedCount} skipped={SkippedCount} " +
               $"act={(Scheduler.Act != null)} publish={(Scheduler.Publish != null)}";
    }
}
