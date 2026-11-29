namespace ShadowsOfMidgard
{
    /// <summary>
    /// The scalar helpers the sensing formulas share, and nothing else.
    ///
    /// WHY THIS FILE EXISTS AT ALL. Two things in the v1 formulas were literals repeated across
    /// files: the 7 m/s speed normaliser (<c>VisibilitySystem.MovementPenalty</c> and
    /// <c>NoiseSystem.MovementNoise</c>) and the linear distance falloff
    /// (<c>SensingEvaluator</c> computed it twice, once against <c>MaxVisualRange</c> and once
    /// against <c>MaxHearingRange</c>). A duplicated constant is a constant that gets changed in
    /// one place, and the two halves of the model then disagree about what "running" means for a
    /// full release before anyone notices. Each lives here exactly once, named, with the reason
    /// for its value attached.
    ///
    /// WHAT IS DELIBERATELY NOT HERE. The peripheral-vision attenuation and the FOV cone cosine
    /// are used in exactly one place (the per-observer perception pass), so they stay there where
    /// their context is. This type is not a dumping ground for maths - a helper nobody calls twice
    /// is a helper that hides where the behaviour actually lives.
    /// </summary>
    public static class SensingMath
    {
        /// <summary>
        /// The speed the movement terms normalise against, in metres per second. v1 wrote it as a
        /// bare <c>7f</c> in two files (<c>VisibilitySystem.cs:92</c>, <c>NoiseSystem.cs:32</c>).
        ///
        /// It is roughly a player's top sprint speed, and its job is to make the config
        /// multipliers mean "the value at full sprint": with <c>MovementPenalty = 0.8</c>, a
        /// sprinting player contributes 0.8 to visibility and a stationary one contributes 0.
        /// The reference points v1 recorded, in raw normalised form before the multiplier:
        /// sneaking (~1.4 m/s) -> 0.20, walking (~2 m/s) -> 0.29, running (~5 m/s) -> 0.71.
        ///
        /// This is a balance constant, not a physical one. Every default in the "3 - Visibility"
        /// and "4 - Noise" config sections was tuned against it, so changing it rescales both
        /// formulas at once - which is precisely why it is one symbol and not two literals.
        /// </summary>
        public const float MaxPlayerSpeed = 7f;

        /// <summary>
        /// <c>Mathf.Clamp01</c> with a defined answer for NaN and the infinities.
        ///
        /// WHY NOT Mathf.Clamp01. Unity's is <c>if (v &lt; 0) return 0; if (v &gt; 1) return 1;
        /// return v;</c>. NaN fails both comparisons, so it falls through and is returned
        /// unchanged. That matters here because these values do not get consumed and discarded -
        /// visibility and noise feed a track's detection accumulator, and once
        /// <c>Detection = Detection + gain * dt</c> has taken a NaN the track is poisoned
        /// permanently: NaN plus anything is NaN, and every threshold comparison against NaN is
        /// false, so the creature can never leave the state it was in and no log line says why.
        ///
        /// NON-FINITE IN, ZERO OUT - including +infinity, which is where this deliberately parts
        /// company with Unity's clamp (it answers 1). Zero is the only value that is safe in every
        /// direction this result can be used: for the additive terms (visibility, noise) zero is
        /// the smallest contribution and therefore the least perception, and for the subtractive
        /// ones (hiding, camo) zero is no concealment, which is exactly what vanilla grants.
        /// Cross-cutting rule 8 - the failure floor is vanilla, and no arithmetic accident may
        /// produce MORE perception than vanilla. Answering 1 for a +infinity that arrived from a
        /// garbage ZDO velocity would do exactly that.
        ///
        /// The ordinary path costs one compare and one branch, the same as Unity's.
        /// </summary>
        public static float Clamp01(float value)
        {
            if (value > 0f)
            {
                if (value < 1f) return value;

                // An ordinary overshoot and an infinity both land here and they are not the same
                // thing: one is a formula saturating, the other is a broken input.
                return float.IsInfinity(value) ? 0f : 1f;
            }

            // Everything <= 0, plus NaN (which fails the comparison above) and -infinity.
            return 0f;
        }

        /// <summary>
        /// A speed in metres per second as a 0..1 fraction of <see cref="MaxPlayerSpeed"/>. This
        /// is v1's <c>Mathf.Clamp01(speed / 7f)</c>, which both movement terms then multiply by
        /// their own config weight.
        /// </summary>
        public static float SpeedFactor(float speed)
        {
            return Clamp01(speed / MaxPlayerSpeed);
        }

        /// <summary>
        /// v1's linear distance falloff, <c>1 - Clamp01(distance / range)</c>
        /// (<c>SensingEvaluator.cs:20-21</c>): 1 at the observer, 0 at the range limit and beyond,
        /// straight line between.
        ///
        /// THE GUARDS ARE NOT DECORATION, AND THEY ARE THE ONE PLACE THE CLAMP'S POLARITY FLIPS.
        /// Everywhere else in the model a non-finite input collapsing to 0 means "no contribution",
        /// which is the safe direction. Here the clamp's result is SUBTRACTED, so a 0 out of
        /// <see cref="Clamp01"/> becomes <c>1 - 0 = 1</c>: FULL sensitivity at every distance.
        /// A range of 0 (a config edited to 0, or a <c>Directives</c> multiplier of 0) divides to
        /// NaN or +infinity and lands exactly there - a setting whose plain meaning is "cannot
        /// sense at all" would produce the opposite. Same for a NaN distance. Both are therefore
        /// answered as 0 before the division, per cross-cutting rule 8.
        /// </summary>
        public static float LinearFalloff(float distance, float range)
        {
            if (!(range > 0f)) return 0f;        // written to catch NaN as well as <= 0
            if (float.IsNaN(distance)) return 0f; // an unknown distance is not a close one
            return 1f - Clamp01(distance / range);
        }

        /// <summary>
        /// <see cref="LinearFalloff"/> from a SQUARED distance, for callers holding one already -
        /// <c>CreatureState.NearestPlayerDistSq</c> above all.
        ///
        /// It takes the square root rather than comparing squares, because the falloff is a curve
        /// and not a threshold: <c>1 - (d*d)/(r*r)</c> is a DIFFERENT, steeper curve than
        /// <c>1 - d/r</c>, and silently substituting it would change how detection scales with
        /// distance everywhere while looking like an optimisation. This overload exists so that
        /// mistake has an obvious right answer sitting next to it.
        /// </summary>
        public static float LinearFalloffSqr(float sqrDistance, float range)
        {
            if (!(range > 0f)) return 0f;
            if (float.IsNaN(sqrDistance)) return 0f;  // same reasoning as LinearFalloff
            if (sqrDistance <= 0f) return 1f;         // standing on the observer
            return 1f - Clamp01(UnityEngine.Mathf.Sqrt(sqrDistance) / range);
        }
    }
}
