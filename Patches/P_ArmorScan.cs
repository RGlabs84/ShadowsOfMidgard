using System;
using HarmonyLib;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // THE ARMOUR CLASSIFICATION TRIGGER
    // =====================================================================================
    //
    // ArmorClassifier's own header states the contract: "NO HARMONY PATCH LIVES HERE,
    // deliberately. The patch package owns the triggers and calls ScanIfNeeded() from them."
    // ArmorDataStore's header repeats it: "No Harmony patch anywhere in the three - the trigger
    // lives in the patch package."
    //
    // Through 1.9.9 the patch package never grew that trigger. ScanIfNeeded() had ZERO call sites
    // in the whole non-legacy tree, so the catalogue was never built and SoM_ArmorData.json was
    // never written - while ArmorDataStore.Init() cheerfully logged "Every equipable item will be
    // classified on this launch and written to '...'" at every startup, because that line is about
    // the file being absent, not about anything having been scheduled to write it.
    //
    // The visible consequence was not an error. It was silence, in both directions:
    //
    //   * ArmorDataStore.GetProfile returns null for every item, because the reverse index is
    //     empty. ArmorUtils treats a null profile as a ZERO contribution (deliberately - rule 8
    //     says an unknown item must perceive LESS, never more), so GetTotalStealthPenalty and
    //     GetTotalNoisePenalty both return 0 for every player.
    //   * VisibilitySystem multiplies that zero by cfg.ArmorVisibility and NoiseSystem by
    //     cfg.ArmorNoise, which at their 0.6/0.6 defaults are two of the largest terms in the
    //     model. Both drop out entirely.
    //
    // So a player in full iron scored exactly as stealthy as one in rags, the on-disk file the
    // user was told to hand-edit never appeared, and nothing anywhere logged a failure - the
    // "uncatalogued item" notice in ArmorDataStore.NoteMiss is capped at eight lines and reads as
    // a modded-item warning rather than as "the catalogue is empty".
    //
    // -------------------------------------------------------------------------------------
    // TWO TRIGGERS, WHICH IS WHAT THE DESIGN ALWAYS SAID
    // -------------------------------------------------------------------------------------
    // ArmorClassifier names Fatty's pair explicitly and the pair is not redundant:
    //
    //   ZNetScene.Awake      EARLY. Verified private void Awake() in the decompile (L69354), so
    //                        the string-named patch target is correct and nothing can hide it.
    //                        On a vanilla-only setup the ObjectDB is already filled here, and
    //                        classifying before any creature has evaluated anything is strictly
    //                        better than classifying after.
    //
    //   Player.OnSpawned     LATE, and the one that actually catches Jotunn-injected modded items,
    //                        which land after ZNetScene.Awake. Lives in P_BaseAI_Lifecycle.cs next
    //                        to the roster poke that already occupies that method.
    //
    // ScanIfNeeded() is idempotent, claims its own run, and reports "not ready" rather than
    // half-scanning an empty database - so calling it from both is the intended usage and not a
    // race. A deferral does not consume one of its three passes per session: the ObjectDB
    // emptiness check returns before the pass counter is touched.
    //
    // -------------------------------------------------------------------------------------
    // NOT GATED ON Runtime.Active OR Runtime.Perceiving
    // -------------------------------------------------------------------------------------
    // Same reasoning as the BaseAI.Awake registration postfix, and stated there in the same words:
    // this is bookkeeping, not perception. A catalogue built while SoM happens to be inert is
    // still a correct catalogue, and gating it would mean a degraded session that later recovers
    // finds an empty index. Runtime.Active governs what SoM DOES with the data.
    // =====================================================================================

    /// <summary>
    /// Postfix on <c>ZNetScene.Awake()</c> (L69354). The early armour-classification trigger.
    ///
    /// Postfix rather than prefix so the scene has finished its own Awake before SoM walks the
    /// item database; the classifier reads <c>ObjectDB.instance</c>, which is unrelated to
    /// ZNetScene, but running after vanilla is the safe default for a hook whose only purpose is
    /// "something has loaded".
    /// </summary>
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    internal static class P_ZNetScene_Awake
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            try
            {
                // False here is the EXPECTED answer on a modded setup - the item database is not
                // populated yet and the Player.OnSpawned trigger is the one that will succeed.
                // ScanIfNeeded logs that deferral itself, exactly once, so there is nothing to
                // report from this call site.
                ArmorClassifier.ScanIfNeeded();
            }
            catch (Exception ex)
            {
                // ScanIfNeeded is documented never to throw, and it catches internally. This is the
                // backstop that keeps a future edit to it from taking ZNetScene.Awake down with it -
                // an exception escaping here would abort scene setup, which is not a survivable
                // failure mode for a cosmetic-adjacent catalogue.
                Runtime.ReportFault("P_ZNetScene_Awake", ex);
            }
        }
    }
}
