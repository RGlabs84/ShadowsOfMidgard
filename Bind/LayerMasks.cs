using System;
using System.Runtime.CompilerServices;
using System.Text;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Every physics layer mask SoM casts against, resolved once, lazily, and - for the one
    /// mask that has a vanilla counterpart - cross-checked against that counterpart.
    ///
    /// WHY THIS IS NOT A CONST. SoM's line-of-sight cast must reproduce vanilla's cast exactly.
    /// Vanilla's is <c>Physics.Raycast(eyePoint, dir, dist, BaseAI.m_viewBlockMask)</c>
    /// (decompile L4617). If SoM's mask has fewer layers than vanilla's, SoM misses occluders
    /// vanilla would have hit and answers "can see" where vanilla answers "cannot see" - i.e.
    /// MORE perception than vanilla, which cross-cutting rule 8 forbids outright. A hardcoded
    /// list is therefore a liability, not a convenience: it is correct only until the day the
    /// game adds a layer.
    /// </summary>
    public static class LayerMasks
    {
        // -----------------------------------------------------------------------------------
        // THE HARDCODED RUNG
        // -----------------------------------------------------------------------------------
        // Byte-for-byte the list vanilla passes to LayerMask.GetMask in BaseAI.Awake (L4027),
        // and byte-for-byte what v1's RaycastUtils.TerrainMask carried. It exists ONLY as the
        // fallback for the window described under ViewBlock below.
        //
        // Carried forward from v1, because the reasoning is still load-bearing: this list
        // deliberately omits the soft-cover layers (piece_nonsolid above all). SoM already
        // models bushes and grass as a detection softener via the vegetation sampler and the
        // hiding term; if those same colliders ALSO hard-blocked line of sight, cover would be
        // counted twice and mobs went blind in any forest - which is what v1 shipped with
        // before the mask was trimmed. Vanilla independently reaches the same list, and
        // matching vanilla is the actual requirement; the v1 rationale just explains why
        // vanilla's choice is also the right one for SoM's own model.
        private static readonly string[] ViewBlockLayerNames =
        {
            "Default", "static_solid", "Default_small", "piece", "terrain", "viewblock", "vehicle"
        };

        // v1 CoroutineManager.UpdatePlayerVegetationCoroutine (OverlapSphereNonAlloc around the
        // player, counting colliders whose name contains "bush"/"grass"). Solid-ish layers only:
        // the sampler counts objects, it does not trace sight, so piece_nonsolid would flood the
        // 10-collider buffer with placed decorations before any actual foliage landed in it.
        private static readonly string[] VegetationLayerNames =
        {
            "Default", "static_solid", "Default_small", "piece"
        };

        // v1 VisibilitySystem.ShadowBonus - a 20 m ray from the player toward the sun. This one
        // DOES include piece_nonsolid, and correctly so: a thatch roof or a canopy casts shade
        // whether or not it blocks a creature's line of sight. Different question, different mask.
        private static readonly string[] ShadowLayerNames =
        {
            "Default", "piece", "piece_nonsolid", "static_solid", "terrain"
        };

        // -----------------------------------------------------------------------------------
        // ViewBlock
        // -----------------------------------------------------------------------------------

        private static int _viewBlock;
        private static bool _viewBlockAuthoritative;
        private static int _fallbackUses;
        private static bool _fallbackWarned;
        private static bool _readFailed;

        /// <summary>
        /// The mask SoM's line-of-sight cast uses. Never 0. Always the same value vanilla's own
        /// cast uses, once vanilla has one.
        ///
        /// WHY THIS RESOLVES LAZILY AND NOT IN PLUGIN Awake. <c>BaseAI.m_viewBlockMask</c> is a
        /// private STATIC int (L3954) initialised to 0 and assigned inside the FIRST
        /// <c>BaseAI.Awake</c> (L4026-4028, behind an <c>if (m_solidRayMask == 0)</c> guard).
        /// Plugin Awake runs during the BepInEx chainloader, long before any creature exists, so
        /// an eager read is deterministically 0 - and 0 is not detectably wrong, it is just a
        /// mask that hits nothing. SoM would have silently fallen through to the hardcoded rung
        /// for the entire session and nobody would ever have seen a log line about it. That is
        /// the specific trap this property exists to avoid.
        ///
        /// So: retry the authoritative read on every access until it succeeds, then freeze. The
        /// retry is one static field load and one compare - cheaper than the branch that would
        /// try to schedule the resolution for "later".
        /// </summary>
        public static int ViewBlock
        {
            get
            {
                if (_viewBlockAuthoritative) return _viewBlock;
                return ResolveViewBlock();
            }
        }

        /// <summary>True once <see cref="ViewBlock"/> has been read off the live game rather
        /// than reconstructed from the hardcoded list.</summary>
        public static bool ViewBlockAuthoritative => _viewBlockAuthoritative;

        private static int ResolveViewBlock()
        {
            int fallback = Fallback;
            int vanilla = 0;

            // The read is isolated in its own non-inlined method so that a member that has been
            // REMOVED from a future build throws MissingFieldException at the JIT of that tiny
            // method, where this catch can see it, instead of poisoning the JIT of ResolveViewBlock
            // itself and taking the whole property down. VanillaBind.Probe would normally have
            // caught that first; this guard covers the case where ViewBlock is touched before the
            // probe has run.
            if (!_readFailed && (!VanillaBind.Probed || VanillaBind.Ok(VanillaBind.BaseAI_ViewBlockMask)))
            {
                try
                {
                    vanilla = ReadVanillaViewBlockMask();
                }
                catch (Exception ex)
                {
                    _readFailed = true;
                    ShadowsOfMidgard.Log?.LogError(
                        "[SoM/LayerMasks] BaseAI.m_viewBlockMask could not be read; falling back to the hardcoded " +
                        $"layer list permanently. SoM's LOS cast can no longer be proven to match vanilla's. {ex.GetType().Name}: {ex.Message}");
                }
            }

            if (vanilla == 0)
            {
                // Not a failure - just "no BaseAI has Awoken yet". Distinct from the removed-member
                // case above, which VanillaBind reports as a capability failure.
                _fallbackUses++;
                if (!_fallbackWarned)
                {
                    _fallbackWarned = true;
                    ShadowsOfMidgard.Log?.LogWarning(
                        "[SoM/LayerMasks] ViewBlock requested before the first BaseAI.Awake assigned " +
                        $"BaseAI.m_viewBlockMask (live BaseAI count: {LiveAiCountSafe()}). Using the hardcoded rung " +
                        $"[{Describe(fallback)}] until vanilla publishes its own. This is expected once at world load.");
                }
                return fallback;
            }

            _viewBlock = vanilla;
            _viewBlockAuthoritative = true;
            CompareDerivations(vanilla, fallback);
            return vanilla;
        }

        // Kept separate and un-inlined on purpose - see the comment at the call site.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int ReadVanillaViewBlockMask()
        {
            // BaseAI.m_viewBlockMask is private static in the shipped assembly; SoM compiles
            // against the publicized copy, so this is a plain field read. No reflection.
            return BaseAI.m_viewBlockMask;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int LiveAiCountSafe()
        {
            try { return BaseAI.BaseAIInstances.Count; }
            catch { return -1; }
        }

        /// <summary>
        /// Cross-checks the two derivations and reports DISAGREEMENT, not merely absence.
        ///
        /// WHY DISAGREEMENT IS THE INTERESTING CASE. A zero mask is loud - nothing occludes and
        /// every creature sees through walls within the first minute of play. A mask that differs
        /// from vanilla's by one layer is silent: SoM and the base game answer differently about
        /// identical geometry, for one class of object, forever. That is the bug class this whole
        /// binding layer exists to catch, and it is only visible by comparison.
        ///
        /// We still return the authoritative value - it is by definition what vanilla's own cast
        /// will use, so it is right regardless of what our list says. What the disagreement means
        /// is that the hardcoded rung is STALE, which matters for the window before the first
        /// BaseAI.Awake; if SoM already answered LOS questions in that window, those answers were
        /// computed against the wrong geometry and the log says how many.
        /// </summary>
        private static void CompareDerivations(int vanilla, int fallback)
        {
            if (vanilla == fallback)
            {
                ShadowsOfMidgard.Log?.LogInfo(
                    $"[SoM/LayerMasks] ViewBlock bound to BaseAI.m_viewBlockMask = 0x{vanilla:X} [{Describe(vanilla)}]; " +
                    "hardcoded rung agrees.");
                return;
            }

            int missingFromOurs = vanilla & ~fallback;   // vanilla occludes on these, we did not
            int extraInOurs = fallback & ~vanilla;       // we occluded on these, vanilla does not

            var sb = new StringBuilder(320);
            sb.Append("[SoM/LayerMasks] VIEW-BLOCK MASK DISAGREEMENT. Vanilla 0x").Append(vanilla.ToString("X"))
              .Append(" [").Append(Describe(vanilla)).Append("] vs SoM's hardcoded rung 0x").Append(fallback.ToString("X"))
              .Append(" [").Append(Describe(fallback)).Append("].");
            if (missingFromOurs != 0)
                sb.Append(" Layers vanilla blocks sight on that the rung MISSES: [")
                  .Append(Describe(missingFromOurs)).Append("] - the rung would have let creatures see through them.");
            if (extraInOurs != 0)
                sb.Append(" Layers the rung blocks on that vanilla does NOT: [")
                  .Append(Describe(extraInOurs)).Append("].");
            sb.Append(" Now using vanilla's value. Update LayerMasks.ViewBlockLayerNames to match.");
            if (_fallbackUses > 0)
                sb.Append(' ').Append(_fallbackUses)
                  .Append(" line-of-sight question(s) were already answered against the stale rung this session.");

            ShadowsOfMidgard.Log?.LogError(sb.ToString());
        }

        // -----------------------------------------------------------------------------------
        // The fallback rung
        // -----------------------------------------------------------------------------------

        private static int _fallback;
        private static bool _fallbackBuilt;

        private static int Fallback
        {
            get
            {
                if (_fallbackBuilt) return _fallback;
                _fallbackBuilt = true;
                _fallback = BuildMask("ViewBlock fallback", ViewBlockLayerNames);

                if (_fallback == 0)
                {
                    // Cannot happen while a layer named "Default" exists (layer 0, bit 1), but if
                    // it ever does: a 0 mask means "nothing occludes", i.e. every creature sees
                    // through every wall - strictly MORE perception than vanilla, which rule 8
                    // forbids. DefaultRaycastLayers over-blocks instead (characters and props
                    // become occluders), which is strictly LESS perception. Wrong, but wrong on
                    // the side the rule mandates.
                    _fallback = Physics.DefaultRaycastLayers;
                    ShadowsOfMidgard.Log?.LogError(
                        "[SoM/LayerMasks] Not one of SoM's view-block layer names exists in this build. " +
                        "Falling back to Physics.DefaultRaycastLayers, which over-blocks sight. Stealth will be " +
                        "far too easy until this is fixed - but a zero mask would make every creature see through " +
                        "walls, and perceiving MORE than vanilla is the one failure mode that is never acceptable.");
                }
                return _fallback;
            }
        }

        // -----------------------------------------------------------------------------------
        // SoM-only masks. These have no vanilla counterpart, so there is nothing to compare
        // against - they are simply the v1 values, resolved once.
        // -----------------------------------------------------------------------------------

        private static int _vegetation = -1;
        private static int _shadow = -1;

        /// <summary>
        /// Overlap mask for the vegetation sampler: which colliders around a player are candidates
        /// for the bush/grass cover count.
        ///
        /// NOTE ON THE FAILURE FLOOR. Unlike <see cref="ViewBlock"/>, a zero mask here is safe under
        /// rule 8. Vanilla grants no cover bonus for foliage at all, so a vegetation term that
        /// samples nothing degrades SoM's perception model TOWARD vanilla, which is the defined
        /// floor - not past it. Hence no emergency rung: if the layers are gone, the term is gone.
        /// </summary>
        public static int Vegetation
        {
            get
            {
                if (_vegetation < 0) _vegetation = BuildMask("Vegetation sampler", VegetationLayerNames);
                return _vegetation;
            }
        }

        /// <summary>
        /// Ray mask for the sun-occlusion test that decides whether a player stands in shadow.
        /// Same floor reasoning as <see cref="Vegetation"/>: vanilla has no shadow bonus, so
        /// losing the term walks back toward vanilla rather than past it.
        /// </summary>
        public static int Shadow
        {
            get
            {
                if (_shadow < 0) _shadow = BuildMask("Shadow ray", ShadowLayerNames);
                return _shadow;
            }
        }

        // -----------------------------------------------------------------------------------
        // Helpers
        // -----------------------------------------------------------------------------------

        /// <summary>
        /// Builds a mask a layer at a time instead of calling <c>LayerMask.GetMask(params)</c>,
        /// because GetMask silently contributes 0 for a name that does not exist. Silently is the
        /// problem: a renamed layer would shrink the mask with no signal at all. NameToLayer
        /// returns -1 for the same case, which is a signal we can log.
        /// </summary>
        private static int BuildMask(string label, string[] names)
        {
            int mask = 0;
            string missing = null;

            for (int i = 0; i < names.Length; i++)
            {
                int layer;
                try { layer = LayerMask.NameToLayer(names[i]); }
                catch { layer = -1; }

                if (layer < 0)
                {
                    missing = missing == null ? names[i] : missing + ", " + names[i];
                    continue;
                }
                mask |= 1 << layer;
            }

            if (missing != null)
            {
                ShadowsOfMidgard.Log?.LogError(
                    $"[SoM/LayerMasks] {label}: layer name(s) absent from this game build: {missing}. " +
                    "The mask is short by those layers - SoM and vanilla will disagree about anything on them.");
            }

            return mask;
        }

        /// <summary>
        /// Renders a mask as its layer names. Used in every log line here, and public because a
        /// bare hex mask in a bug report tells nobody anything.
        /// </summary>
        public static string Describe(int mask)
        {
            if (mask == 0) return "<empty>";

            var sb = new StringBuilder(96);
            for (int i = 0; i < 32; i++)
            {
                if ((mask & (1 << i)) == 0) continue;
                if (sb.Length > 0) sb.Append(", ");

                string name = null;
                try { name = LayerMask.LayerToName(i); }
                catch { /* LayerToName cannot throw in practice; costs nothing to be sure */ }

                if (string.IsNullOrEmpty(name)) sb.Append("layer").Append(i);
                else sb.Append(name);
            }
            return sb.ToString();
        }
    }
}
