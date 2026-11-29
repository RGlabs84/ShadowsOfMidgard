using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Environmental cover: how much the world is concealing a player, 0..1.
    ///
    /// v1 <c>Systems/HidingSystem.cs:31</c>, ported term for term:
    ///
    ///     hiding = Clamp01(bush + grass + crouch)
    ///       bush   = bushHits  &gt; 0 ? cfg.BushBonus        : 0     (default 0.40)
    ///       grass  = grassHits &gt; 0 ? cfg.GrassBonus_Hiding : 0     (default 0.25)
    ///       crouch = IsCrouching   ? cfg.CrouchBonus       : 0     (default 0.15)
    ///
    /// Consumed through <see cref="PlayerProfile.EffectiveVisibility"/>, which is v1's
    /// <c>SensingEvaluator.cs:15</c> unchanged: <c>Visibility * (1 - Hiding) * (1 - Camo)</c>.
    ///
    /// =====================================================================================
    /// THE THREE TERMS ARE BINARY, AND THAT IS v1's BEHAVIOUR, NOT A SIMPLIFICATION
    /// =====================================================================================
    /// The collider COUNTS are thrown away here - one bush conceals exactly as much as thirty
    /// (v1 <c>:39-63</c>, survey §3). It has one useful consequence worth knowing at the call
    /// site: a truncated overlap query (see <see cref="VegetationSampler.TruncatedSamples"/>)
    /// cannot change this answer as long as at least one bush made it into the buffer, because
    /// nothing past the first one is ever read. It can still flip the answer when EVERY
    /// vegetation collider was crowded out of the buffer by other geometry - the count then comes
    /// back as a true zero rather than as a low number - which is why the sampler counts and
    /// reports truncation rather than treating it as noise.
    ///
    /// <see cref="VisibilitySystem"/>'s grass term does read the count, so the two consumers have
    /// genuinely different exposure to that failure.
    ///
    /// =====================================================================================
    /// THE GRASS DOUBLE-COUNT IS DELIBERATE AND IS BEING CARRIED FORWARD
    /// =====================================================================================
    /// The same <see cref="PlayerProfile.GrassHits"/> sample feeds both the grass term here and
    /// <see cref="PlayerProfile.VisGrass"/>, and <see cref="PlayerProfile.EffectiveVisibility"/>
    /// then multiplies the two results together - so one grass collider reduces effective
    /// visibility twice, multiplicatively (survey §3, §12.2). Plan WP-4 is explicit that known
    /// quirks stay, documented, and are fixed in 2.1, one behavioural variable at a time; removing
    /// it here while five other things move would make the balance regression unattributable.
    ///
    /// =====================================================================================
    /// WHAT IS GONE FROM v1
    /// =====================================================================================
    /// v1's <c>HidingSystem.VegetationMask</c> (<c>:7-19</c>) was dead code - this system casts no
    /// rays and never did. The one physics query behind the bush and grass terms lives in
    /// <see cref="VegetationSampler"/>, which owns the mask through
    /// <see cref="LayerMasks.Vegetation"/>.
    ///
    /// The four debug strings v1 built at every call site are gone too. This system writes its
    /// terms into the profile and <see cref="PlayerProfile.EmitSenseDebug"/> prints them ONCE per
    /// player per tick, after the enable check, instead of once per observing creature with the
    /// interpolated string already boxed and built (survey §9A).
    /// </summary>
    public static class HidingSystem
    {
        /// <summary>
        /// Computes this player's hiding factor and publishes it, with its three terms, onto the
        /// profile. Returns the factor for the convenience of a caller that wants it immediately.
        ///
        /// Called once per player per tick by the scheduler - never per observing creature. Every
        /// input is player-intrinsic (survey §0), so a second creature looking at the same player
        /// in the same tick reads this same number rather than recomputing it.
        /// </summary>
        public static float Evaluate(PlayerProfile profile, float now)
        {
            if (profile == null) return 0f;

            // SOMConfig.Active is a readonly static initialised inline, so unlike v1's `cfg` it
            // cannot be null. v1's null branch and its disabled branch both returned 0f.
            StealthConfigModel cfg = SOMConfig.Active;

            if (!cfg.EnableHidingSystem)
            {
                // Zeroed rather than left alone. v1 recomputed from scratch on every read, so
                // switching the system off took effect immediately; v2 caches, so a stale 0.65
                // would otherwise sit on the profile concealing the player indefinitely after the
                // toggle. Zero is also the value cross-cutting rule 8 wants: no concealment is
                // exactly vanilla, which has no foliage-cover mechanic at all.
                profile.SetHiding(0f, 0f, 0f, 0f);
                return 0f;
            }

            // The staleness gate, not a raw read of GrassHits/BushHits. A player who was standing
            // in a bush when the sampler last visited them and has since run into the open must
            // not keep the bush bonus: cover that is not there is concealment the observer never
            // agreed to. The out values are zero when the sample has expired or was never taken,
            // so this reads correctly whether or not anyone checks the bool - see
            // VegetationSampler's remarks on why "never sampled" must mean NO cover rather than
            // assumed cover.
            VegetationSampler.TryGetCover(profile, now, out int grassHits, out int bushHits);

            float hiding = Compute(bushHits, grassHits, profile.IsCrouching, cfg,
                                   out float bush, out float grass, out float crouch);

            profile.SetHiding(hiding, bush, grass, crouch);
            return hiding;
        }

        /// <summary>
        /// The formula on its own, with no profile and no side effects: v1's three terms and its
        /// clamp, exactly.
        ///
        /// Split out from <see cref="Evaluate"/> so the arithmetic can be exercised directly - the
        /// plan names evaluator parity as a top risk of the whole rewrite, and a formula that can
        /// only be reached through a live <see cref="PlayerProfile"/>, a live roster and a physics
        /// query is a formula nothing will ever assert against.
        ///
        /// <paramref name="crouching"/> is passed in rather than read from the player because
        /// <c>Player.IsCrouching()</c> is sampled once per tick by
        /// <see cref="PlayerProfile.RefreshPose"/> and reused by the noise, hiding and aim-point
        /// rules; v1 called it three times per evaluation for the same answer (survey Tier 1).
        /// </summary>
        public static float Compute(int bushHits, int grassHits, bool crouching, StealthConfigModel cfg,
                                    out float bush, out float grass, out float crouch)
        {
            bush = 0f;
            grass = 0f;
            crouch = 0f;

            if (cfg == null) return 0f;

            // v1 :39-50, :52-63, :65-68. Binary in the count, by design - see the class remarks.
            if (bushHits > 0) bush = cfg.BushBonus;
            if (grassHits > 0) grass = cfg.GrassBonus_Hiding;
            if (crouching) crouch = cfg.CrouchBonus;

            return Mathf.Clamp01(bush + grass + crouch);
        }
    }
}
