using UnityEngine;
using UnityEngine.UI;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// The eye icon: colour is how aware the world is OF YOU, size is how visible you are.
    ///
    /// =====================================================================================
    /// EVERY WRITE IS CHANGE-GATED. THIS IS THE POINT OF THE FILE.
    /// =====================================================================================
    /// v1 wrote <c>color</c> and <c>localScale</c> unconditionally, every frame, forever. Both of
    /// its inputs came from <c>Mathf.Lerp(current, target, dt * 8f)</c>, which is asymptotic and
    /// never actually reaches its target - so the value differed by an epsilon every frame, defeated
    /// Unity's own equality short-circuits, and drove a full Canvas vertex rebuild every frame with
    /// the player standing perfectly still.
    ///
    /// Two fixes, and both are needed:
    ///   * The smoother SNAPS to the target inside an epsilon, so a settled value is exactly equal
    ///     frame to frame rather than merely close.
    ///   * Each write compares against the last value actually written, so an unchanged frame does
    ///     no work at all - not even the comparison Unity would have done internally.
    ///
    /// =====================================================================================
    /// THE SMOOTHER IS FRAMERATE-INDEPENDENT. v1's WAS NOT.
    /// =====================================================================================
    /// <c>Mathf.Lerp(a, b, dt * k)</c> converges at a rate that depends on how often it is called,
    /// so v1's gem visibly reacted faster at 144 fps than at 30. The exponential form below settles
    /// in the same wall-clock time at any framerate.
    /// </summary>
    public sealed class StealthGem : MonoBehaviour
    {
        // ---- authored geometry ----
        private const float Size = 40f;

        /// <summary>Scale at zero visibility and at full visibility. v1 declared this same
        /// 0.5..1.4 range and then made the top of it unreachable - see <see cref="Apply"/>.</summary>
        private const float MinScale = 0.5f;
        private const float MaxScale = 1.4f;

        /// <summary>Seconds to settle. Derived from v1's rate constant of 8 so the feel is
        /// unchanged, but expressed as a time so it means the same thing at every framerate.</summary>
        private const float SettleTime = 0.125f;

        /// <summary>Below this, a smoothed value snaps to its target. Roughly a quarter of one
        /// 8-bit colour step and far below one screen pixel of scale, so the snap is invisible -
        /// its only job is to make a settled value stop changing so the change gate can catch it.</summary>
        private const float SnapEpsilon = 0.001f;

        // ---- pulse, for Engaged ----
        private const float PulseRateRadPerSec = 6f;   // v1's rate: ~0.955 Hz
        private const float PulseMinScale = 1f;
        private const float PulseMaxScale = 1.3f;

        private Image _image;
        private RectTransform _rect;

        private float _smoothVis;
        private float _pulsePhase;

        // True while a polled drag is in flight. While it is up, ApplyPosition does not run.
        //
        // WITHOUT IT THE WIDGET FIGHTS THE POINTER. Apply() re-asserts ConfiguredPosition() every
        // frame, and the config entry is only written on release - so every dragged frame moved the
        // rect and the very next frame moved it back. The element juddered in place and could not
        // be repositioned at all.
        private bool _dragging;

        // Screen-space mouse position on the previous polled frame; the drag moves the rect by
        // the per-frame delta.
        private Vector2 _lastMouse;

        // The last values actually pushed into Unity. The change gate compares against these.
        private Color _lastColor = new Color(-1f, -1f, -1f, -1f);
        private float _lastScale = float.NaN;
        private Vector2 _lastPos = new Vector2(float.NaN, float.NaN);

        /// <summary>Builds the gem under <paramref name="parent"/>. Returns null on failure.</summary>
        public static StealthGem Create(Transform parent)
        {
            if (parent == null) return null;

            var go = new GameObject("SoM_StealthGem", typeof(RectTransform));
            go.transform.SetParent(parent, false);

            var gem = go.AddComponent<StealthGem>();
            gem.Build();
            return gem;
        }

        private void Build()
        {
            _rect = GetComponent<RectTransform>();
            _image = gameObject.AddComponent<Image>();

            _image.sprite = SpriteLoader.Load(SpriteLoader.EyeIcon);
            _image.color = Color.white;
            _image.preserveAspect = true;

            // NEVER a raycast target. Dragging is POLLED - see PollDrag for why the textbook
            // IDragHandler route can never work under the vanilla Hud - so the widget needs
            // nothing from the EventSystem, and with no raycast flag to manage it is INCAPABLE of
            // intercepting a click under any setting. The 2.0.1 dilemma (draggable XOR
            // click-transparent) is structurally gone, not configured away.
            _image.raycastTarget = false;

            // BOTTOM-LEFT ANCHOR, NOT v1's SCREEN CENTRE.
            //
            // v1 never touched anchorMin/anchorMax/pivot, so they stayed at Unity's default of
            // (0.5, 0.5) - which made the configured position an offset from the MIDDLE OF THE
            // SCREEN. The shipped default of (80, 80) therefore put the eye 80 px up and right of
            // dead centre, on top of the crosshair and the thing the player was aiming at. Anchoring
            // to the bottom-left corner makes the same numbers mean "80 px in from the corner",
            // which is where a HUD element belongs and what the config description always claimed.
            // Existing configs keep their values and the element moves; this is called out in the
            // changelog because a HUD element relocating is exactly the sort of change a user
            // notices and reports as a bug.
            _rect.anchorMin = Vector2.zero;
            _rect.anchorMax = Vector2.zero;
            _rect.pivot = new Vector2(0.5f, 0.5f);
            _rect.sizeDelta = new Vector2(Size, Size);

            _smoothVis = 0f;
            ApplyPosition(ConfiguredPosition(), force: true);
        }

        /// <summary>
        /// One frame of gem. <paramref name="visibility"/> is the local player's own 0..1 visibility;
        /// <paramref name="state"/> is the highest alertness any creature holds ABOUT THEM.
        /// </summary>
        public void Apply(float visibility, VanillaAlertness state, float dt)
        {
            if (_image == null || _rect == null) return;

            if (PollDrag(_rect, ref _dragging, ref _lastMouse, out bool save))
            {
                // The drag owns the position this frame. _lastPos tracks what it wrote so an
                // ABORTED drag (cursor re-locked mid-hold) differs from the configured value and
                // snaps back below, while a completed one compares equal and costs nothing.
                _lastPos = _rect.anchoredPosition;
            }
            else
            {
                if (save)
                {
                    Vector2 pos = _rect.anchoredPosition;
                    if (SOMConfig.UI_EyePosX != null) SOMConfig.UI_EyePosX.Value = pos.x;
                    if (SOMConfig.UI_EyePosY != null) SOMConfig.UI_EyePosY.Value = pos.y;

                    // NOT ConfigFile.Save(). v1 flushed the whole config file to disk on every
                    // drag release, from two widgets independently. BepInEx writes the file on
                    // its own when an entry changes and again at shutdown.
                    _lastPos = pos;
                }
                ApplyPosition(ConfiguredPosition(), force: false);
            }

            SetColor(ColorFor(state));

            // Smoothed EVERY frame, including while pulsing. It used to be skipped by the Engaged
            // early-out, so a creature that disengaged handed the gem a visibility value frozen
            // from before the fight and the scale popped from the pulse to that stale number
            // before easing to the real one. Four lines up costs nothing and removes the pop.
            _smoothVis = Smooth(_smoothVis, Mathf.Clamp01(visibility), dt);

            if (state == VanillaAlertness.Engaged)
            {
                // Pulse. The phase advances only while engaged and is wrapped into 0..2pi so a long
                // session cannot accumulate a float large enough to cost Mathf.Sin its precision -
                // v1's phase was unbounded and monotonic for the lifetime of the process.
                _pulsePhase += dt * PulseRateRadPerSec;
                if (_pulsePhase > Mathf.PI * 2f) _pulsePhase -= Mathf.PI * 2f;

                float t = (Mathf.Sin(_pulsePhase) + 1f) * 0.5f;
                SetScale(Mathf.Lerp(PulseMinScale, PulseMaxScale, t));
                return;
            }

            _pulsePhase = 0f;

            // THE FULL RANGE, WHICH v1 NEVER REACHED. v1 wrote
            //
            //     Mathf.Lerp(0.5f, 1.4f, _smoothVis / 2f)
            //
            // against a visibility that is already Clamp01'd. The stray /2 capped the lerp's t at
            // 0.5, so the scale never exceeded 0.95 and a fully-exposed player got a gem SMALLER
            // than the authored size. The declared 1.4 was unreachable for the whole 1.x line.
            SetScale(Mathf.Lerp(MinScale, MaxScale, _smoothVis));
        }

        /// <summary>
        /// The four-rung ramp. Two corrections against v1, both of which had to happen before the
        /// eye was legible at all.
        ///
        /// =====================================================================================
        /// AN Image.color IS A MULTIPLY. THE ARTWORK HAS TO BE BRIGHT OR THE TINT IS BLACK.
        /// =====================================================================================
        /// The shipped eye.png was a 40x40 stone tile with EVERY PIXEL AT ALPHA 255 and an average
        /// luminance of 103/255. Multiplying that by <c>Color.blue</c> (0, 0, 1) produced an opaque
        /// square of roughly RGB(0, 0, 100) - a near-black patch in the corner of a dark HUD. It
        /// only became visible when a creature noticed you and the tint changed to yellow or red,
        /// which is exactly how the first external test reported it: "the eye comes and disappears
        /// with detection". Nothing was wrong with the code; the icon could not survive its own
        /// tint.
        ///
        /// The asset is fixed alongside this (alpha-masked to a disc, levels lifted so the bright
        /// parts reach 253), and the original flat version is kept beside it as
        /// <c>Assets\eye-flat-original.png</c>. That is half the fix. The other half is here: a
        /// FULLY SATURATED primary is the worst possible tint for a greyscale sprite, because it
        /// zeroes two channels. Every rung below keeps a floor in all three, so the icon reads as
        /// itself at every rung and the hue is what carries the state.
        ///
        /// Unaware is the rung this matters most for - it is what the player looks at for 99% of a
        /// session, and "calm" must not mean "gone".
        ///
        /// =====================================================================================
        /// ENGAGED IS NOT THE SAME RED AS ALERTED
        /// =====================================================================================
        /// v1 painted both rungs <c>Color.red</c> and distinguished them only by the pulse, so a
        /// still screenshot could not tell "something is hunting you" from "something is fighting
        /// you" - the two rungs the whole model exists to separate.
        /// </summary>
        private static Color ColorFor(VanillaAlertness state)
        {
            switch (state)
            {
                // Amber, not Color.yellow: the green channel stays under 1 so Suspicious cannot be
                // mistaken for the noise meter's yellow band at a glance.
                case VanillaAlertness.Suspicious: return new Color(1f, 0.78f, 0.20f, 1f);

                // Warm red with a green/blue floor, so the sprite's interior detail survives.
                case VanillaAlertness.Alerted: return new Color(1f, 0.28f, 0.22f, 1f);

                // Deeper and darker than Alerted, and it pulses. Still not black-red.
                case VanillaAlertness.Engaged: return new Color(0.80f, 0.10f, 0.12f, 1f);

                // Unaware. A pale ice blue, NOT Color.blue - see the type comment. Bright enough to
                // be found on a dark HUD, cold enough to read as "nothing is looking at you".
                default: return new Color(0.62f, 0.80f, 1f, 1f);
            }
        }

        private Vector2 ConfiguredPosition()
        {
            // Null-checked because the HUD can legitimately draw a frame before the config entries
            // exist - SOMConfig.Init runs first in Awake, but a failed bind leaves them null rather
            // than throwing, and a HUD that NREs is worse than a HUD in the wrong corner.
            float x = SOMConfig.UI_EyePosX != null ? SOMConfig.UI_EyePosX.Value : 80f;
            float y = SOMConfig.UI_EyePosY != null ? SOMConfig.UI_EyePosY.Value : 80f;
            return new Vector2(x, y);
        }

        private void ApplyPosition(Vector2 pos, bool force)
        {
            if (!force && pos == _lastPos) return;
            _rect.anchoredPosition = pos;
            _lastPos = pos;
        }

        private void SetColor(Color c)
        {
            if (c == _lastColor) return;
            _image.color = c;
            _lastColor = c;
        }

        private void SetScale(float s)
        {
            // NaN-safe by construction: the comparison is false when _lastScale is NaN, which is its
            // initial value, so the first frame always writes.
            if (s == _lastScale) return;
            _rect.localScale = new Vector3(s, s, 1f);
            _lastScale = s;
        }

        /// <summary>
        /// Framerate-independent exponential approach, with a snap so a settled value stops moving.
        /// Shared shape with <see cref="NoiseMeter"/>; kept as two small copies rather than a
        /// utility class because each is four lines and the alternative is a dependency between two
        /// widgets that have no other reason to know about each other.
        /// </summary>
        internal static float Smooth(float current, float target, float dt)
        {
            if (dt <= 0f) return current;

            float next = Mathf.Lerp(current, target, 1f - Mathf.Exp(-dt / SettleTime));
            return Mathf.Abs(target - next) < SnapEpsilon ? target : next;
        }

        // =====================================================================================
        // DRAGGING IS POLLED, NOT EVENT-DRIVEN. EVENT DELIVERY TO THE HUD CANVAS IS MENU-DEPENDENT.
        // =====================================================================================
        // The first 2.0.x implementation was the textbook one - IBeginDragHandler/IDragHandler +
        // raycastTarget - and live testing (2026-08-23, switch on, cursor free) showed it working
        // with the PAUSE MENU open and not working earlier in the very same session. Whether a
        // pointer event reaches a widget parented under Hud.m_rootObject depends on what else is
        // on screen: whichever GUI currently owns the cursor sits above the HUD in the canvas
        // stack and can take or block the raycast before it gets there. That is a dependency on
        // vanilla's UI layering that SoM does not control and that differs from menu to menu - a
        // drag that works in one menu and silently dies in another reads as haunted. (v1 dodged
        // all of this by building its OWN canvas with its own raycaster - the same construction
        // whose duplicate EventSystem swallowed clicks game-wide.)
        //
        // Reading UnityEngine.Input directly needs nothing delivered at all, so the drag works in
        // EVERY menu that frees the cursor. It also means the widgets are NEVER raycast targets,
        // so they cannot block or consume a click - the drawback that made 2.0.1 ship dragging
        // off by default is structurally gone. The one residual: a press that starts a drag is
        // not consumed either, so it also reaches whatever UI happens to sit under the widget.
        // In the HUD corner, that is nothing.

        /// <summary>
        /// Whether the widgets should watch the mouse THIS FRAME. Shared with
        /// <see cref="NoiseMeter"/>, like <see cref="Smooth"/>. Two conditions:
        ///
        ///   * UI_AllowDrag - the user's lock switch, on by default. Null-tolerant in the same
        ///     direction as its default, so a failed bind behaves like a fresh install.
        ///   * The hardware cursor is actually free. During play Valheim locks it, which pins
        ///     Input.mousePosition to screen centre - there is nothing meaningful to poll, and a
        ///     drag in flight when a menu closes is aborted rather than saved.
        /// </summary>
        internal static bool DragWanted()
        {
            if (SOMConfig.UI_AllowDrag != null && !SOMConfig.UI_AllowDrag.Value) return false;
            return Cursor.visible || Cursor.lockState != CursorLockMode.Locked;
        }

        // The rect currently being dragged, across BOTH widgets. One drag at a time: if the user
        // stacks the two and presses on the overlap, the first widget polled that frame claims
        // the press and the other never sees it. Unity's overloaded null-compare makes a rect
        // destroyed mid-drag read as null here, so a stale claim cannot outlive its widget.
        private static RectTransform s_activeDrag;

        /// <summary>
        /// One frame of polled drag for <paramref name="rect"/>. Returns true while the drag owns
        /// the rect's position; <paramref name="save"/> is true on exactly the frame the button
        /// is released over a finished drag, and the CALLER persists the position to its own
        /// config entries. An abort (switch flipped, cursor re-locked) returns false with
        /// <paramref name="save"/> false, so the rect snaps back to its configured position.
        /// </summary>
        internal static bool PollDrag(RectTransform rect, ref bool dragging, ref Vector2 lastMouse, out bool save)
        {
            save = false;
            if (rect == null) { dragging = false; return false; }

            if (!DragWanted())
            {
                if (dragging && s_activeDrag == rect) s_activeDrag = null;
                dragging = false;
                return false;
            }

            Vector2 mouse = Input.mousePosition;

            if (!dragging)
            {
                if (!Input.GetMouseButtonDown(0) || s_activeDrag != null) return false;

                // The hit test respects the rect's current scale, so a gem shrunk to half size
                // presents exactly the disc the player sees, not the authored 40x40.
                Canvas canvas = rect.GetComponentInParent<Canvas>();
                Camera cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay
                    ? canvas.worldCamera : null;
                if (!RectTransformUtility.RectangleContainsScreenPoint(rect, mouse, cam)) return false;

                s_activeDrag = rect;
                dragging = true;
                lastMouse = mouse;
                return true;
            }

            if (!Input.GetMouseButton(0))
            {
                if (s_activeDrag == rect) s_activeDrag = null;
                dragging = false;
                save = true;
                return false;
            }

            if (mouse != lastMouse)
            {
                // The delta is in screen pixels and the position is in canvas units, so the
                // canvas scale factor is applied once rather than assumed to be 1.
                Canvas canvas = rect.GetComponentInParent<Canvas>();
                float scale = canvas != null ? canvas.scaleFactor : 1f;
                if (scale <= 0f) scale = 1f;

                rect.anchoredPosition += (mouse - lastMouse) / scale;
                lastMouse = mouse;
            }
            return true;
        }

        /// <summary>Shows or hides without touching anything else. Cheap when already correct -
        /// Unity's SetActive short-circuits on an unchanged value.</summary>
        public void SetVisible(bool visible)
        {
            if (gameObject.activeSelf != visible) gameObject.SetActive(visible);
        }
    }
}
