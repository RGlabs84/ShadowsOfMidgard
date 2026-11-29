using System;
using UnityEngine;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // THE HUD
    // =====================================================================================
    //
    // Two widgets and the code that feeds them. It is deliberately not a MonoBehaviour of its own:
    // the plugin already has exactly one Update, the scheduler is driven from it, and a second
    // driver would be a second thing to keep in step with world teardown.
    //
    // -------------------------------------------------------------------------------------
    // IT NEVER CREATES A CANVAS, A CANVASSCALER, A GRAPHICRAYCASTER OR AN EVENTSYSTEM
    // -------------------------------------------------------------------------------------
    // v1 created all four, in the BepInEx chainloader, before Valheim had loaded anything. The
    // EventSystem is the one that did real damage: its guard was
    // `if (FindAnyObjectByType<EventSystem>() == null)`, which at chainloader time is ALWAYS true
    // because the game has not built its UI yet. So the branch reliably fired, SoM's EventSystem and
    // StandaloneInputModule were created and marked DontDestroyOnLoad, and when Valheim later
    // brought up its own there were two - at which point Unity disables all but the first and the
    // game's input module is the one that loses. That is the swallowed-clicks bug this mod family is
    // known for.
    //
    // The fix is not a better guard. It is to have nothing to guard: the widgets are parented under
    // Hud.instance.m_rootObject, so they are children of VANILLA'S canvas and inherit its
    // CanvasScaler. (Pointer events are another matter: whether a raycast reaches the HUD canvas
    // depends on which GUI is open above it, which is why widget dragging is polled rather than
    // event-driven - see StealthGem.PollDrag.) Three consequences fall out for free, all of which
    // v1 got wrong:
    //
    //   * The HUD hides when the game hides its HUD. Vanilla moves m_rootObject off-screen
    //     (L39367/L39371) for cutscenes and the hide-HUD key; v1's independent DontDestroyOnLoad
    //     canvas stayed visible over all of them.
    //   * The widgets are destroyed with the HUD on world exit, so there is nothing to leak.
    //   * Resolution scaling matches the rest of the HUD exactly, because it IS the rest of the HUD.
    //
    // -------------------------------------------------------------------------------------
    // IT READS THE LOCAL PLAYER'S OWN TRACK. NEVER THE AGGREGATE.
    // -------------------------------------------------------------------------------------
    // v1's gem colour was `max(CurrentState)` over every creature in the awareness dictionary within
    // 64 m. AwarenessData has no player dimension, so CurrentState meant "this creature is alert
    // ABOUT SOMETHING" - not about you. On a shared world a wolf hunting somebody else thirty metres
    // away turned your gem red, and so did any creature aggroed by a boar fight. The stealth
    // indicator was measuring other people's combat.
    //
    // v2 asks each creature for ITS TRACK ON YOU - Tracks.TryGet(localPlayerId) - and takes the
    // highest rung of those. A creature with no track on you contributes nothing, which is also the
    // distance filter: a track only exists for a player who has been inside the creature's admission
    // radius, so the arbitrary 64 m constant is gone with it.
    // =====================================================================================

    /// <summary>
    /// SoM's heads-up display. Created lazily on the first frame a local player and a vanilla
    /// <c>Hud</c> both exist, and driven from the plugin's single <c>Update</c>.
    /// </summary>
    public static class StealthHud
    {
        private static StealthGem _gem;
        private static NoiseMeter _meter;

        // The Hud instance the widgets were parented to. Vanilla rebuilds its Hud on world load, so
        // holding it is how a stale parent is detected - see EnsureBuilt.
        private static Hud _boundHud;

        private static bool _reportedBuildFailure;

        /// <summary>True when the widgets exist and are parented to the current Hud.</summary>
        public static bool Built => _gem != null && _meter != null && _boundHud != null;

        /// <summary>
        /// One frame. Safe to call every frame from anywhere, including before a world exists and
        /// after one has been torn down. Never throws.
        /// </summary>
        public static void Tick()
        {
            try
            {
                // Client-only by construction rather than by a headless test: a dedicated server has
                // no local player, so this returns on the first line and no UI code runs there at
                // all. That is also why the HUD is not gated on Runtime.Active - it must keep
                // answering while SoM is degraded, because an honest read of the local player's own
                // visibility and noise is still true and is the only feedback the user has.
                Player local = Player.m_localPlayer;
                if (local == null)
                {
                    Teardown();
                    return;
                }

                bool wanted = SOMConfig.EnableStealthUI == null || SOMConfig.EnableStealthUI.Value;

                if (!wanted)
                {
                    // Hide rather than destroy. Toggling the config back on is instant, and the two
                    // widgets cost nothing while inactive.
                    _gem?.SetVisible(false);
                    _meter?.SetVisible(false);
                    return;
                }

                if (!EnsureBuilt()) return;

                _gem.SetVisible(true);
                _meter.SetVisible(true);

                float dt = Time.deltaTime;
                long localId = PlayerRegistry.LocalPlayerId;

                float visibility;
                float noise;

                // The measured factors, when SoM has produced any. PlayerProfile is written by the
                // scheduler's per-player sensing pass; SensesValid is false before the first one, and
                // before that the honest answer is the floor rather than a stale or invented number.
                if (localId != 0L && PlayerRegistry.TryGet(localId, out PlayerProfile p) &&
                    p != null && p.SensesValid)
                {
                    // EffectiveVisibility, not raw Visibility: it is Visibility * (1 - Hiding) *
                    // (1 - Camo), i.e. the number the perception model actually uses. v1's gem
                    // showed the raw term, so crouching in a bush - the entire point of the mod -
                    // did not shrink the eye.
                    visibility = Mathf.Clamp01(p.EffectiveVisibility);
                    noise = Mathf.Clamp01(p.Noise);
                }
                else
                {
                    visibility = 0f;
                    noise = 0f;
                }

                VanillaAlertness state = HighestAlertnessAbout(localId);

                _gem.Apply(visibility, state, dt);
                _meter.Apply(noise, dt);
            }
            catch (Exception ex)
            {
                Runtime.ReportFault("StealthHud.Tick", ex);
            }
        }

        /// <summary>
        /// The highest rung any creature currently holds on <paramref name="localId"/>.
        ///
        /// Walks the registry by index rather than enumerating: this runs every frame, and a foreach
        /// over an IEnumerable boxes its enumerator. Reads the creature's track on the LOCAL PLAYER
        /// specifically - never <c>TrackTable.TryGetBest</c>, which answers "who is this creature
        /// most aware of" and would light the gem for somebody else's chase.
        /// </summary>
        private static VanillaAlertness HighestAlertnessAbout(long localId)
        {
            if (localId == 0L) return VanillaAlertness.Unaware;

            var highest = VanillaAlertness.Unaware;
            int count = CreatureRegistry.Count;

            for (int i = 0; i < count; i++)
            {
                CreatureState cs = CreatureRegistry.At(i);
                if (cs == null || cs.Retired) continue;

                // An exempt creature is another mod's to model, and SoM's track on it is not a
                // statement about what it is doing. Excluded so the HUD agrees with the rest of the
                // mod about which creatures SoM speaks for.
                if (cs.IsExempt) continue;

                TrackTable tracks = cs.Tracks;
                if (tracks == null || !tracks.TryGet(localId, out int slot)) continue;

                ref Track trk = ref tracks.At(slot);

                // Never measured, so its Unaware is an absence of information rather than a
                // measurement - and it cannot raise the maximum anyway. Skipped explicitly so the
                // intent is on the page rather than resting on Unaware happening to be zero.
                if (trk.LastEvalTime <= 0f) continue;

                if (trk.State > highest) highest = trk.State;

                // Nothing can beat the top rung, and on a busy screen this exits the walk early in
                // exactly the situation where the walk is longest.
                if (highest == VanillaAlertness.Engaged) break;
            }

            return highest;
        }

        private static bool EnsureBuilt()
        {
            Hud hud = Hud.instance;

            // No Hud yet. Normal during load; the next frame tries again.
            if (hud == null)
            {
                if (Built) Teardown();
                return false;
            }

            // A different Hud than the one the widgets hang from - vanilla rebuilt it on a world
            // change. The old widgets went down with the old Hud, so drop the references rather than
            // reparenting destroyed objects.
            if (_boundHud != null && _boundHud != hud) Teardown();

            if (Built) return true;

            try
            {
                GameObject root = hud.m_rootObject;
                if (root == null) return false;

                Transform parent = root.transform;

                if (_gem == null) _gem = StealthGem.Create(parent);
                if (_meter == null) _meter = NoiseMeter.Create(parent);

                if (_gem == null || _meter == null)
                {
                    if (!_reportedBuildFailure)
                    {
                        _reportedBuildFailure = true;
                        ShadowsOfMidgard.Log?.LogError(
                            "[SoM/UI] the HUD widgets could not be created. SoM is fully functional " +
                            "without them; only the on-screen indicator is missing.");
                    }
                    return false;
                }

                _boundHud = hud;
                ShadowsOfMidgard.Log?.LogInfo("[SoM/UI] stealth HUD attached to the vanilla Hud root.");
                return true;
            }
            catch (Exception ex)
            {
                Runtime.ReportFault("StealthHud.EnsureBuilt", ex);
                return false;
            }
        }

        /// <summary>
        /// Drops the widgets. Called on world exit, on plugin teardown, and whenever vanilla
        /// replaces its Hud. Idempotent.
        ///
        /// The GameObjects are destroyed explicitly even though they are children of a Hud that is
        /// usually being destroyed anyway - "usually" is not "always", and a widget that survives
        /// its own teardown path is a widget that will one day be found parented to nothing,
        /// rendering over the main menu.
        /// </summary>
        public static void Teardown()
        {
            try
            {
                if (_gem != null) UnityEngine.Object.Destroy(_gem.gameObject);
                if (_meter != null) UnityEngine.Object.Destroy(_meter.gameObject);
            }
            catch (Exception ex)
            {
                Runtime.ReportFault("StealthHud.Teardown", ex);
            }

            _gem = null;
            _meter = null;
            _boundHud = null;
        }
    }
}
