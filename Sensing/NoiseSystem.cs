namespace ShadowsOfMidgard
{
    /// <summary>
    /// How much noise one player is making, before anybody listens.
    ///
    /// <c>noise = Clamp01((movement + armor) * (1 - crouch) * (1 - weather))</c>
    ///
    /// NOTE THE POLARITY, IT IS THE OPPOSITE OF VISIBILITY'S. Visibility counts UP toward being
    /// noticed from a lit baseline and subtracts concealment; noise counts up from silence and is
    /// then attenuated by masking. A standing player in cloth in clear weather makes almost no
    /// noise at all, which is why the disabled value here (0) and the disabled value in
    /// <see cref="VisibilitySystem"/> (also 0) mean opposite things while pointing the same way -
    /// see <see cref="NoiseWhenDisabled"/>.
    ///
    /// =====================================================================================
    /// THE REDUCTIONS ATTENUATE. THEY USED TO SUBTRACT, AND THAT MADE THE WHOLE CHANNEL DEAD.
    /// =====================================================================================
    /// v1, and v2.0.0 which ported it term for term, computed
    ///
    ///     noise = Clamp01(movement + armor - crouch - weather)
    ///
    /// with <c>CrouchNoiseReduction = 0.6</c> and <c>WeatherNoiseReduction = 0.4</c>. Those two
    /// constants sum to 1.0, and 1.0 is EXACTLY the ceiling of the additive half: movement maxes
    /// at <c>MovementNoise</c> (0.7) and armour at <c>ArmorNoise</c> x 0.5 (0.3). So a crouching
    /// player in any weather was pinned at zero noise no matter what they did - sprinting, in full
    /// metal, it still came out zero. The first external test session confirmed it: 243 of 243
    /// sampled ticks read <c>noise=0.00</c>, with the sub-terms sitting at
    /// <c>move=0.31 armor=0.57 crouch=0.60 weather=0.40</c>. The hearing half of the detection
    /// model could not fire once in that entire session, and the HUD's noise bar never left its
    /// floor, which is how the defect was reported: "the bar is stuck".
    ///
    /// THE CONFIG FILE ALREADY DESCRIBED THE FIXED BEHAVIOUR. Both entries are documented as
    /// "Fraction of your noise removed..." and CrouchNoiseReduction adds "1.0 = crouching is
    /// silent". A fraction of a total is a multiplication; the code was subtracting an absolute.
    /// The two agree only at 1.0, which is why the description reads as true until you check any
    /// other value: at 0.6 the promise is "60% quieter" and the arithmetic delivered "silent".
    /// This file now does what the config file always said it did, so no setting changes meaning
    /// and no description had to be rewritten to match a new model.
    ///
    /// The change IS a balance change and is deliberate. It cannot make anyone louder than the old
    /// model did - <c>(m+a)(1-c)(1-w) &gt;= m+a-c-w</c> is false in general, but every default
    /// combination moves DOWN from the un-reduced total and the ceiling is unchanged at
    /// <c>movement + armor</c>. What it removes is the floor collapse, not the quiet.
    ///
    /// THE CADENCE IS THE v2 CHANGE. v1 computed this once per OBSERVING AI although every input
    /// (velocity, crouch, equipped armour, the weather) belongs to the player alone. It now runs
    /// once per player per tick and is published into <see cref="PlayerProfile"/>; the hearing
    /// falloff, which is the only observer-dependent part, is applied later by the perception pass.
    ///
    /// ORDERING. Like <see cref="VisibilitySystem"/>, this reads <see cref="PlayerProfile.Speed"/>
    /// and <see cref="PlayerProfile.IsCrouching"/> off the profile, so it must run after
    /// <c>PlayerRegistry.RefreshPoses</c> in the same tick.
    /// </summary>
    public static class NoiseSystem
    {
        /// <summary>
        /// What is published when the noise system is switched off, or when there is nothing to
        /// measure. v1's own disabled path (<c>NoiseSystem.cs:11</c>) and v1's brain
        /// (<c>SensingEvaluator.cs:11</c>) both used 0, so there is no discrepancy to resolve here
        /// as there was for visibility.
        ///
        /// 0 IS SILENCE, WHICH IS LESS PERCEPTION. Noise is consumed as
        /// <c>noise * hearFalloff &gt; HearingThreshold</c>, so 0 makes the hearing half of
        /// detection unreachable and the creature is left with sight. Cross-cutting rule 8 forbids
        /// producing MORE perception than vanilla, never less - and vanilla's own
        /// <c>BaseAI.CanHearTarget</c> is a plain range test that SoM's patch declines to override
        /// when it has nothing to say, so vanilla hearing is still there underneath.
        /// </summary>
        private const float NoiseWhenDisabled = 0f;

        // =============================================================================
        // ENTRY POINT
        // =============================================================================

        /// <summary>
        /// Recomputes this player's noise and publishes it through
        /// <see cref="PlayerProfile.SetNoise"/>. Once per player per tick, never per creature.
        /// The caller owns <see cref="PlayerProfile.MarkSensed"/>.
        /// </summary>
        public static void Update(PlayerProfile profile)
        {
            if (profile == null) return;

            StealthConfigModel cfg = SOMConfig.Active;

            // As in VisibilitySystem: v1's `cfg == null` test is dropped, not ported. Active is a
            // readonly field initialised at static construction and cannot be null.
            Player p = profile.Player;

            // Publishing the floor rather than returning early, so that a tick which cannot
            // measure anything never leaves last tick's numbers behind to be stamped fresh.
            if (!cfg.EnableNoiseSystem || p == null || !profile.PoseValid)
            {
                profile.SetNoise(NoiseWhenDisabled, 0f, 0f, 0f, 0f);
                return;
            }

            float movement = MovementNoise(profile, cfg);
            float armor = ArmorNoise(p, cfg);
            float crouch = CrouchReduction(profile, cfg);
            float weather = WeatherReduction(cfg);

            // ATTENUATION, NOT SUBTRACTION. See the type comment for the measurement that forced
            // this. The two reductions are read as the fractions the config file has always
            // described them as, and they are applied in series so that "60% quieter" and "40%
            // masked" compose to 24% of the original rather than to silence.
            //
            // Clamped on the way in as well as on the way out: both entries are range-bound to
            // 0..1 by Binder, but a ServerSync push from an older or hand-edited server is not,
            // and a reduction above 1 would flip the sign of the product and turn masking into
            // amplification - the one direction cross-cutting rule 8 forbids.
            float quietFactor = (1f - SensingMath.Clamp01(crouch)) * (1f - SensingMath.Clamp01(weather));
            float noise = SensingMath.Clamp01((movement + armor) * quietFactor);

            profile.SetNoise(noise, movement, armor, crouch, weather);

            // No debug emission here - see the note in VisibilitySystem.Update. All four sensing
            // lines are emitted together by Scheduler.SensePlayers through
            // PlayerProfile.EmitSenseDebug, which is the only way [Hiding] and [Camo] ever reach
            // the log at all.
        }

        // =============================================================================
        // TERMS - v1 NoiseSystem, term for term
        // =============================================================================

        /// <summary>
        /// Moving makes noise, v1 <c>:26-34</c>.
        ///
        /// Normalize against max player speed (~7 m/s) so the config multiplier stays meaningful:
        /// 0.7 = 70% noise at max sprint. Sneaking (~1.4 m/s) -> 0.14, walking (~2 m/s) -> 0.20,
        /// running (~5 m/s) -> 0.50.
        ///
        /// Shares <see cref="PlayerProfile.Speed"/> with the visibility movement term - one ZDO
        /// read and one square root per player per tick, where v1 paid for two per observing AI.
        /// </summary>
        private static float MovementNoise(PlayerProfile profile, StealthConfigModel cfg)
        {
            float normalized = SensingMath.SpeedFactor(profile.Speed);
            return normalized * cfg.MovementNoise;
        }

        /// <summary>
        /// Metal rattles, cloth does not, v1 <c>:36-40</c>. The 0.5/0.25/0.1 per-material values
        /// live in <see cref="ArmorUtils.GetTotalArmorNoise"/> and are v1's; this term applies only
        /// the config weight. An uncatalogued item contributes nothing (rule 8).
        /// </summary>
        private static float ArmorNoise(Player p, StealthConfigModel cfg)
        {
            float armor = ArmorUtils.GetTotalArmorNoise(p);
            return armor * cfg.ArmorNoise;
        }

        /// <summary>
        /// Crouching is quieter, v1 <c>:42-45</c>. Binary, and returned as the FRACTION of the
        /// total to remove - the caller multiplies by <c>(1 - this)</c>. It is still reported to
        /// the debugger and to <see cref="PlayerProfile.NoiseCrouch"/> as the raw fraction, so a
        /// log line reading <c>crouch=0.60</c> means "60% removed" rather than "0.60 subtracted".
        ///
        /// <see cref="PlayerProfile.IsCrouching"/> is <c>Player.IsCrouching()</c> sampled once for
        /// the tick - v1 asked the animator again here, again in the hiding term and again for the
        /// line-of-sight aim point. It reads false for a player whose animator is missing, which
        /// forfeits this reduction rather than granting it for free.
        /// </summary>
        private static float CrouchReduction(PlayerProfile profile, StealthConfigModel cfg)
        {
            return profile.IsCrouching ? cfg.CrouchNoiseReduction : 0f;
        }

        /// <summary>
        /// Rain, snow and mist mask sound, v1 <c>:47-58</c>. Binary and world-global: any one of
        /// the three gives the whole reduction, and two of them together give no more. Returned as
        /// a FRACTION, exactly like <see cref="CrouchReduction"/>.
        ///
        /// v1 DUPLICATED THE CLASSIFICATION HERE instead of using <see cref="EnvironmentUtils"/> -
        /// it dereferenced <c>EnvMan.instance</c> directly, guarded it by hand, and ran a fourth
        /// <c>ToLowerInvariant()</c> per call on top of the three the visibility term already paid
        /// for (survey §9E). The substring test it performed is identical to the one
        /// <see cref="EnvironmentUtils"/> now caches, and a null <c>EnvMan</c> reads as no weather
        /// in both, so this is the same answer with the allocations removed. It also means the two
        /// weather terms can no longer drift apart, which the duplicated copy made inevitable.
        ///
        /// The "ThunderStorm is not rain" quirk applies here exactly as it does to visibility, and
        /// is documented once on <see cref="EnvironmentUtils.IsRaining"/>.
        /// </summary>
        private static float WeatherReduction(StealthConfigModel cfg)
        {
            if (EnvironmentUtils.IsRaining() || EnvironmentUtils.IsSnowing() || EnvironmentUtils.IsMisty())
                return cfg.WeatherNoiseReduction;

            return 0f;
        }
    }
}
