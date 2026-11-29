using UnityEngine;
using UnityEngine.UI;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// A horizontal bar showing how much noise the local player is making.
    ///
    /// Same change-gating and same framerate-independent smoothing as <see cref="StealthGem"/>, and
    /// for the same reason: v1 rewrote <c>sizeDelta</c> and the fill colour every frame off an
    /// asymptotic lerp, so an idle player standing still drove a Canvas rebuild forever.
    /// </summary>
    public sealed class NoiseMeter : MonoBehaviour
    {
        private const float BarWidth = 90f;
        private const float BarHeight = 12f;

        /// <summary>Inset of the fill inside the backing rect, in pixels, on every edge. The
        /// uncovered ring of backing plate this leaves IS the meter's border - there is no separate
        /// frame quad, which is why the plate is nearly opaque black rather than a light wash.</summary>
        private const float Padding = 1f;

        private Image _background;
        private Image _fill;
        private RectTransform _rect;
        private RectTransform _fillRect;

        private float _smoothNoise;

        // See the matching fields on StealthGem for why both of these exist.
        private bool _dragging;
        private Vector2 _lastMouse;

        private Color _lastFillColor = new Color(-1f, -1f, -1f, -1f);
        private float _lastFillWidth = float.NaN;
        private Vector2 _lastPos = new Vector2(float.NaN, float.NaN);

        /// <summary>Builds the meter under <paramref name="parent"/>. Returns null on failure.</summary>
        public static NoiseMeter Create(Transform parent)
        {
            if (parent == null) return null;

            var go = new GameObject("SoM_NoiseMeter", typeof(RectTransform));
            go.transform.SetParent(parent, false);

            var meter = go.AddComponent<NoiseMeter>();
            meter.Build();
            return meter;
        }

        private void Build()
        {
            _rect = GetComponent<RectTransform>();

            _background = gameObject.AddComponent<Image>();

            // NEARLY OPAQUE, AND DARKER THAN IT WAS.
            //
            // At (0.1, 0.1, 0.1, 0.7) the plate was a translucent wash: over bright terrain it read
            // as a pale grey slab, and with the fill sitting at zero width - which is where the old
            // noise formula pinned it for an entire test session - the plate WAS the whole widget.
            // A featureless pale rectangle that never moves is what got reported as "the bar is
            // stuck and white". Nearly-opaque near-black gives the fill something to read against
            // and gives the 1px border ring an edge you can actually see.
            _background.color = new Color(0.04f, 0.04f, 0.05f, 0.92f);

            // Never a raycast target - dragging is polled, so the meter needs nothing from the
            // EventSystem and cannot intercept a click. See the long note on StealthGem.PollDrag.
            _background.raycastTarget = false;

            // Bottom-left anchored, same correction as the gem - v1 left this at Unity's centre
            // default, so the configured position was an offset from the middle of the screen.
            _rect.anchorMin = Vector2.zero;
            _rect.anchorMax = Vector2.zero;
            _rect.pivot = new Vector2(0.5f, 0.5f);
            _rect.sizeDelta = new Vector2(BarWidth, BarHeight);

            var fillGo = new GameObject("SoM_NoiseFill", typeof(RectTransform));
            fillGo.transform.SetParent(transform, false);

            _fillRect = fillGo.GetComponent<RectTransform>();
            _fill = fillGo.AddComponent<Image>();
            _fill.color = Color.green;
            _fill.raycastTarget = false;

            // Left edge, vertically stretched, pivot on the left so the bar grows rightward.
            _fillRect.anchorMin = new Vector2(0f, 0f);
            _fillRect.anchorMax = new Vector2(0f, 1f);
            _fillRect.pivot = new Vector2(0f, 0.5f);

            // THE PADDING v1 SET AND THEN IMMEDIATELY DESTROYED.
            //
            // v1 wrote offsetMin/offsetMax to inset the fill by 1 px on all four edges, and then, on
            // the very next line, wrote `sizeDelta = new Vector2(0f, 0f)`. On a Y-stretched rect a
            // sizeDelta.y of 0 means "exactly the parent's height", which wiped the vertical inset
            // it had just applied - and every subsequent frame re-asserted it, because the per-frame
            // update also passed 0f as the y component. The horizontal inset survived by accident.
            //
            // Setting anchoredPosition and the y component of sizeDelta directly says what is meant
            // and cannot be undone by the width update, which now only ever writes x.
            _fillRect.anchoredPosition = new Vector2(Padding, 0f);
            _fillRect.sizeDelta = new Vector2(0f, -Padding * 2f);

            _smoothNoise = 0f;
            ApplyPosition(ConfiguredPosition(), force: true);
        }

        /// <summary>One frame of meter. <paramref name="noise"/> is the local player's own 0..1 noise.</summary>
        public void Apply(float noise, float dt)
        {
            if (_fill == null || _fillRect == null || _rect == null) return;

            if (StealthGem.PollDrag(_rect, ref _dragging, ref _lastMouse, out bool save))
            {
                // Same bookkeeping as the gem: track the dragged position so an aborted drag
                // snaps back and a completed one settles for free.
                _lastPos = _rect.anchoredPosition;
            }
            else
            {
                if (save)
                {
                    Vector2 pos = _rect.anchoredPosition;
                    if (SOMConfig.UI_NoisePosX != null) SOMConfig.UI_NoisePosX.Value = pos.x;
                    if (SOMConfig.UI_NoisePosY != null) SOMConfig.UI_NoisePosY.Value = pos.y;
                    _lastPos = pos;
                }
                ApplyPosition(ConfiguredPosition(), force: false);
            }

            // Clamped BEFORE smoothing, not after. v1 clamped only the value used for the width and
            // fed the raw one to the colour branches, so an out-of-range input would have driven the
            // third branch's lerp past t=1 and produced a colour off the end of the ramp.
            _smoothNoise = StealthGem.Smooth(_smoothNoise, Mathf.Clamp01(noise), dt);

            SetFillWidth(_smoothNoise * (BarWidth - Padding * 2f));
            SetFillColor(ColorFor(_smoothNoise));
        }

        /// <summary>v1's three-segment ramp, verbatim: green to yellow to orange to red.</summary>
        private static Color ColorFor(float n)
        {
            if (n < 0.33f)
                return Color.Lerp(Color.green, Color.yellow, n / 0.33f);

            if (n < 0.66f)
                return Color.Lerp(Color.yellow, new Color(1f, 0.5f, 0f), (n - 0.33f) / 0.33f);

            return Color.Lerp(new Color(1f, 0.5f, 0f), Color.red, (n - 0.66f) / 0.34f);
        }

        private Vector2 ConfiguredPosition()
        {
            float x = SOMConfig.UI_NoisePosX != null ? SOMConfig.UI_NoisePosX.Value : 80f;
            float y = SOMConfig.UI_NoisePosY != null ? SOMConfig.UI_NoisePosY.Value : 40f;
            return new Vector2(x, y);
        }

        private void ApplyPosition(Vector2 pos, bool force)
        {
            if (!force && pos == _lastPos) return;
            _rect.anchoredPosition = pos;
            _lastPos = pos;
        }

        private void SetFillWidth(float w)
        {
            if (w == _lastFillWidth) return;

            // Only x. The y component keeps the padding set in Build; v1 rewrote it to 0 here every
            // frame, which is what erased its own vertical inset.
            _fillRect.sizeDelta = new Vector2(w, -Padding * 2f);
            _lastFillWidth = w;
        }

        private void SetFillColor(Color c)
        {
            if (c == _lastFillColor) return;
            _fill.color = c;
            _lastFillColor = c;
        }

        /// <summary>Shows or hides without touching anything else.</summary>
        public void SetVisible(bool visible)
        {
            if (gameObject.activeSelf != visible) gameObject.SetActive(visible);
        }
    }
}
