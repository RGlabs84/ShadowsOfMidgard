using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// How visible one player is, before anybody looks at them.
    ///
    /// <c>vis = Clamp01(light - shadow - grass - weather + movement + armor)</c>
    ///
    /// =====================================================================================
    /// WHAT CHANGED FROM v1, AND WHAT DID NOT
    /// =====================================================================================
    /// THE ARITHMETIC IS v1's, WITH ONE DELIBERATE EXCEPTION. Every term, every constant and every
    /// quirk below is v1 <c>Systems/VisibilitySystem.cs</c> term for term (plan WP-4: "known quirks
    /// stay, documented, and are fixed in 2.1 - one behavioural variable at a time"). If a number
    /// here looks wrong, it is wrong in v1 too and there is a comment saying so; changing it is a
    /// 2.1 balance change, not a port fix.
    ///
    /// THE EXCEPTION, 2.0.9: the light term's INPUT. It is one variable - the sun's brightness is
    /// now its intensity times the grey level of its colour, where v1 read the intensity alone -
    /// and it was taken early because under v1's reading a clear Valheim midnight scored exactly
    /// the same as noon. <see cref="SunBrightness"/> has the measurement. The formula, the clamp,
    /// the night floor and LightPenalty are all still v1's.
    ///
    /// WHAT CHANGED IS WHO ASKS AND HOW OFTEN. v1's <c>GetVisibility(Player)</c> was called once
    /// per OBSERVING AI, and survey §0 found not one observer-dependent input in it: sun exposure,
    /// the shadow raycast, velocity, equipped armour and the weather are properties of the PLAYER
    /// alone. At the design ceiling of 200 creatures that was 200 identical evaluations of the
    /// same number, each carrying a <c>Physics.Raycast</c> (survey §9F) and a full inventory walk
    /// (§9B). This runs ONCE PER PLAYER PER TICK and publishes into <see cref="PlayerProfile"/>.
    ///
    /// The distance falloff and the field-of-view cone are NOT here. They depend on who is
    /// looking, so they belong to the per-observer perception pass, which multiplies them onto
    /// <see cref="PlayerProfile.EffectiveVisibility"/>.
    ///
    /// =====================================================================================
    /// ORDERING REQUIREMENT
    /// =====================================================================================
    /// <see cref="Update"/> reads <see cref="PlayerProfile.Position"/>, <see cref="PlayerProfile.Speed"/>
    /// and <see cref="PlayerProfile.GrassHits"/> off the profile rather than off the <c>Player</c>.
    /// It must therefore run AFTER <c>PlayerRegistry.RefreshPoses</c> in the same tick, and after
    /// whatever cadence the vegetation sampler runs on. Reading a pose one tick stale puts the
    /// shadow ray up to 1.25 m from where the player is - through a doorway, in the worst case.
    /// </summary>
    public static class VisibilitySystem
    {
        // =============================================================================
        // v1's MAGIC NUMBERS, NAMED
        // =============================================================================
        // Named, not changed. v1 had each of these as a bare literal with a comment beside it;
        // the value and the comment are both carried over.

        /// <summary>
        /// The visibility floor at total darkness (v1 <c>VisibilitySystem.cs:54</c>). The light term
        /// runs from 0.15 here to <c>0.15 + LightPenalty</c> in full sun - with the 0.35 default, a
        /// player in a crypt starts at 0.15, a player under a clear vanilla moon at about 0.29 (see
        /// <see cref="SunBrightness"/>) and a player at noon at 0.50.
        /// </summary>
        private const float NightFloor = 0.15f;

        /// <summary>
        /// The sun brightness assumed when there is no sun object to ask (v1 <c>:48</c>), which
        /// pins the term at <c>0.15 + 0.35 * 0.5 = 0.325</c>.
        ///
        /// MEASURED, AND IT IS ONLY A FALLBACK. Survey §8 found nothing in either Valheim assembly
        /// that assigns <c>RenderSettings.sun</c>, and feared it was null in practice - which would
        /// have made this constant the light term for the whole session and switched
        /// <see cref="ShadowBonus"/> off. It is not null: the scene's lighting settings name it. A
        /// headless probe on 2026-09-30 found it is the very same Light as
        /// <c>EnvMan.instance.m_dirLight</c> ('_GameMain/_Environment/Directional Light', the only
        /// directional light in the scene, same instance id), which is the light EnvMan.SetEnv turns
        /// into the moon at night. So RenderSettings.sun IS vanilla's sun and moon, no swap to
        /// m_dirLight is needed, and this constant only answers for a scene that has no sun.
        /// </summary>
        private const float SunlessLight = 0.5f;

        /// <summary>Metres above the player's root the shadow ray starts (v1 <c>:65</c>) - roughly chest height.</summary>
        private const float ShadowRayHeight = 1.5f;

        /// <summary>Length of the shadow ray, in metres (v1 <c>:68</c>). Anything solid within 20 m toward the sun shades the player.</summary>
        private const float ShadowRayLength = 20f;

        /// <summary>Visibility reduction per overlapping grass collider (v1 <c>:81</c>).</summary>
        private const float GrassPerHit = 0.15f;

        /// <summary>Ceiling on the grass reduction, i.e. four hits (v1 <c>:81</c>).</summary>
        private const float GrassCap = 0.6f;

        /// <summary>Fog densities at or below this contribute nothing (v1 <c>:116</c>).</summary>
        private const float FogEpsilon = 0.01f;

        /// <summary>
        /// What is published when the visibility system is switched off, or when there is nothing
        /// to measure.
        ///
        /// THIS IS 0, AND 0 MEANS INVISIBLE. Work it through: this value is consumed as
        /// <c>vis * (1 - hiding) * (1 - camo) * falloff &gt; VisionThreshold</c>, so 0 makes the
        /// visual half of detection unreachable and the creature falls back on hearing alone.
        /// That is LESS perception than vanilla, which cross-cutting rule 8 permits; the rule
        /// forbids only producing MORE. And it is what v1 actually did in the brain -
        /// <c>SensingEvaluator.cs:10</c> reads
        /// <c>cfg.EnableVisibilitySystem ? VisibilitySystem.GetVisibility(p) : 0f</c>, never
        /// reaching the <c>return 1f</c> early-out inside the getter. That 1f was only ever seen by
        /// the HUD, which called the getter directly.
        ///
        /// NOT TO BE CONFUSED WITH <see cref="PlayerProfile.ResetSenses"/>, which parks visibility
        /// at 1. That is the "SoM has no opinion" state and it is guarded by
        /// <see cref="PlayerProfile.SensesValid"/> being false, so nothing reads it as a
        /// measurement (rule 9: no opinion means let the original run). This constant is the
        /// opposite case - a deliberate, published opinion that the user asked for by turning the
        /// system off.
        /// </summary>
        private const float VisibilityWhenDisabled = 0f;

        // =============================================================================
        // ENTRY POINT
        // =============================================================================

        /// <summary>
        /// Recomputes this player's visibility and publishes it through
        /// <see cref="PlayerProfile.SetVisibility"/>. Called once per player per tick by the
        /// sensing driver, never per creature.
        ///
        /// The caller owns <see cref="PlayerProfile.MarkSensed"/> - it stamps all four factors as
        /// fresh together, and must not run until every one of them has been written.
        /// </summary>
        // Takes 'now' because the grass term reads the vegetation sample through its staleness
        // gate; see GrassBonus. NoiseSystem.Update needs no clock, so it does not take one.
        public static void Update(PlayerProfile profile, float now)
        {
            if (profile == null) return;

            StealthConfigModel cfg = SOMConfig.Active;

            // v1 also tested `cfg == null`. SOMConfig.Active is a readonly field initialised at
            // static construction (Config/SOMConfig.cs:70), so that branch is unreachable and is
            // dropped rather than ported - a dead null check reads as though the field might be
            // null and invites somebody to make it so.
            Player p = profile.Player;

            // No live player object, or a pose that has never been refreshed, means the inputs
            // below are stale or absent. Publishing the floor rather than returning is deliberate:
            // returning would leave last tick's numbers in place, and the driver would then stamp
            // them fresh.
            if (!cfg.EnableVisibilitySystem || p == null || !profile.PoseValid)
            {
                profile.SetVisibility(VisibilityWhenDisabled, 0f, 0f, 0f, 0f, 0f, 0f);
                return;
            }

            // One read and one Unity alive-check for both sun-dependent terms. v1 fetched
            // RenderSettings.sun three times across two methods (:48, :62, :66) and null-checked it
            // twice; the property cannot change between these two statements, so this is the same
            // arithmetic with fewer native calls.
            Light sun = RenderSettings.sun;
            bool hasSun = sun != null;

            float light = LightExposure(hasSun ? SunBrightness(sun) : SunlessLight, cfg);
            float shadow = hasSun ? ShadowBonus(profile, sun, cfg) : 0f;
            float grass = GrassBonus(profile, now);
            float weather = WeatherReduction(cfg);
            float movement = MovementPenalty(profile, cfg);
            float armor = ArmorVisibility(p, cfg);

            float vis = SensingMath.Clamp01(light - shadow - grass - weather + movement + armor);

            profile.SetVisibility(vis, light, shadow, grass, weather, movement, armor);

            // NO DEBUG EMISSION HERE. The old comment on this line said the driver could ALSO call
            // profile.EmitSenseDebug() and that the throttle would collapse the duplicate -
            // "harmless, but pick one". Nobody picked. This system and NoiseSystem each logged
            // themselves, EmitSenseDebug had no caller anywhere in the mod, and HidingSystem and
            // CamoSystem have no logging of their own - so [Hiding] and [Camo] were absent from
            // every log SoM has ever produced, including the external test session that was meant
            // to explain a HUD reading nobody could account for. Those two are exactly the terms
            // EffectiveVisibility (the eye's size) is built from.
            //
            // The choice is now made and it is made in one place: Scheduler.SensePlayers calls
            // EmitSenseDebug once per player per tick, after MarkSensed, and emits all four.
        }

        // =============================================================================
        // TERMS - v1 VisibilitySystem, term for term
        // =============================================================================

        /// <summary>
        /// Ambient light, v1 <c>:45-58</c>. World-global: v1's <c>Player p</c> argument was never
        /// touched, so it is not taken here.
        ///
        /// Day/night visibility difference:
        ///   Dark   (brightness=0): 0.15 base - darkness makes stealth much easier
        ///   Bright (brightness=1): 0.50 base - bright light makes the player easy to spot
        /// The LightPenalty config scales the day-side bonus above the night floor.
        ///
        /// <paramref name="sunBrightness"/> is <see cref="SunBrightness"/>, not the raw intensity v1
        /// passed - the one input this file changed (see the class remarks).
        /// </summary>
        private static float LightExposure(float sunBrightness, StealthConfigModel cfg)
        {
            float dayBonus = cfg.LightPenalty;  // default 0.35 -> day peak 0.15 + 0.35 * 1 = 0.50
            return SensingMath.Clamp01(NightFloor + dayBonus * SensingMath.Clamp01(sunBrightness));
        }

        /// <summary>
        /// How bright the sun or moon is: the light's intensity times the grey level of its colour.
        /// That product is exactly what vanilla counts for a directional light in its own stealth
        /// check (<c>StealthSystem.GetLightLevel</c>: <c>light.intensity * light.color.grayscale</c>).
        ///
        /// WHY NOT THE INTENSITY ALONE, WHICH IS WHAT v1 AND 2.0.0-2.0.8 READ. Valheim does not make
        /// night by turning the light down. EnvMan.SetEnv turns the same light round into the moon
        /// and gives it each environment's dark, blue night colour; the intensity it sets is the
        /// environment's m_lightIntensityNight, and in the commonest weathers that is as high as the
        /// day's. Intensity is also already past the top of LightExposure's clamp by day, so
        /// intensity alone told SoM that a clear midnight was noon. Measured from the environment
        /// table (TheEye client dump, 2026-09-03), day / night:
        ///
        ///                  intensity      intensity x grey     light term (LightPenalty 0.35)
        ///     Clear        1.70 / 1.00     1.37 / 0.39          v1 0.50 / 0.50   now 0.50 / 0.29
        ///     Rain         0.50 / 0.77     0.46 / 0.24          v1 0.33 / 0.42   now 0.31 / 0.23
        ///     Snow         1.20 / 0.40     0.98 / 0.17          v1 0.50 / 0.29   now 0.49 / 0.21
        ///
        /// Under v1 a rainy night was BRIGHTER than a rainy day. A night-focused server found it in
        /// play (2026-09-30): nights gave stealth no edge at all. Clear days still saturate the clamp
        /// and score what they always did; nights, dusk and dim weather now score darker.
        ///
        /// A dedicated server that never runs SetEnv keeps the scene's own light (intensity 1.3,
        /// grey 0.90 = 1.17 by the same probe), which saturates the clamp exactly as the bare
        /// intensity did - no change there.
        /// </summary>
        private static float SunBrightness(Light sun)
        {
            return sun.intensity * sun.color.grayscale;
        }

        /// <summary>
        /// Standing in shade, v1 <c>:60-70</c>. One raycast from chest height toward the sun; if
        /// anything solid is within 20 m along that line the player is shaded and the whole
        /// <c>cfg.ShadowBonus</c> applies. Binary - there is no partial shade.
        ///
        /// THE MASK. v1 built its own <c>LayerMask.GetMask("Default", "piece", "piece_nonsolid",
        /// "static_solid", "terrain")</c> and confusingly called the field <c>VegetationMask</c>.
        /// That is byte-for-byte <see cref="LayerMasks.Shadow"/>, which is where it now lives.
        /// Note that this mask DOES include <c>piece_nonsolid</c> while the line-of-sight mask does
        /// not, and correctly so: a thatch roof casts shade whether or not it blocks sight.
        ///
        /// THIS IS THE ONE RAYCAST IN THE PLAYER-INTRINSIC SET. It is also the entire reason the
        /// hoist out of the per-observer loop was worth doing.
        /// </summary>
        private static float ShadowBonus(PlayerProfile profile, Light sun, StealthConfigModel cfg)
        {
            // profile.Position is the same transform.position v1 read, sampled once this tick by
            // PlayerRegistry.RefreshPose - see the ordering requirement on the class.
            Vector3 pos = profile.Position + Vector3.up * ShadowRayHeight;
            Vector3 sunDir = -sun.transform.forward;

            bool inShadow = Physics.Raycast(pos, sunDir, ShadowRayLength, LayerMasks.Shadow);
            return inShadow ? cfg.ShadowBonus : 0f;
        }

        /// <summary>
        /// Cover from ground clutter, v1 <c>:72-84</c>: <c>Min(hits * 0.15, 0.6)</c>, saturating at
        /// four overlapping colliders.
        ///
        /// TWO QUIRKS, BOTH PRESERVED.
        /// (1) <c>cfg.GrassBonus</c> IS DEAD CONFIG. It is declared, bound and server-synced under
        ///     "3 - Visibility"/"GrassBonus", and v1's grass term never read it - the 0.15 and the
        ///     0.6 are hardcoded (survey §12.1). A user turning that dial sees no effect. Wiring it
        ///     up would silently rescale the term for every existing config, so it stays dead until
        ///     2.1 deals with it deliberately. <c>cfg</c> is not even taken here, so the compiler
        ///     will not let a later edit quietly start using it.
        /// (2) THE SAME SAMPLE IS COUNTED TWICE. <see cref="PlayerProfile.GrassHits"/> also drives
        ///     the hiding term, and the two are then multiplied - one grass collider reduces
        ///     effective visibility along two independent paths (survey §3). v1 did this; it is
        ///     documented on <see cref="PlayerProfile.HideGrass"/> and is a 2.1 item.
        ///
        /// WHERE THE COUNT COMES FROM. v1 read <c>CoroutineManager.PlayerGrassHitCount</c>, a
        /// dictionary written ONLY for <c>Player.m_localPlayer</c> (survey §7), so every remote
        /// player permanently scored 0 and lost up to 0.6 of reduction the host got free. It is now
        /// a per-player field on the profile, written by the vegetation sampler for everyone.
        /// Survey §7.4 warns the honest measured value may still be 0 nearly everywhere, because
        /// vanilla ground clutter is instanced rendering with no colliders at all - 0 is the safe
        /// reading, it claims no cover.
        /// </summary>
        private static float GrassBonus(PlayerProfile profile, float now)
        {
            // Through the staleness gate, NOT a raw read of profile.GrassHits.
            //
            // The raw field holds whatever the sampler last wrote, however long ago that was. The
            // sampler visits one player per frame, so on a busy server a given player's sample can
            // be several hundred milliseconds old - long enough to sprint clear of the grass that
            // produced it. HidingSystem already reads through VegetationSampler.TryGetCover, so a
            // raw read here would have left the two halves of the SAME sample disagreeing: the
            // player's hiding term would correctly collapse to zero the moment the sample went
            // stale, while their visibility term went on granting cover that is no longer there.
            //
            // That is the "two perception models on one creature" failure the plan warns about,
            // just at the level of one term rather than one method. It is rule-8-safe either way -
            // stale cover only ever makes the player HARDER to see, never easier - which is exactly
            // why it would have survived testing indefinitely.
            VegetationSampler.TryGetCover(profile, now, out int hitsCount, out _);

            float grassBonus = 0f;
            if (hitsCount > 0)
            {
                grassBonus = Mathf.Min(hitsCount * GrassPerHit, GrassCap);
            }
            return grassBonus;
        }

        /// <summary>
        /// Moving makes you easier to see, v1 <c>:86-94</c>.
        ///
        /// Normalize against max player speed (~7 m/s) so the config multiplier stays meaningful:
        /// 0.8 = 80% vis at max sprint. Sneaking (~1.4 m/s) -> 0.16, walking (~2 m/s) -> 0.23,
        /// running (~5 m/s) -> 0.57.
        ///
        /// The speed itself is <see cref="PlayerProfile.Speed"/>, one <c>GetVelocity().magnitude</c>
        /// for the whole tick. v1 took that ZDO read and that square root once here and again in
        /// <c>NoiseSystem.MovementNoise</c>, per observing AI, for the same number.
        /// </summary>
        private static float MovementPenalty(PlayerProfile profile, StealthConfigModel cfg)
        {
            float normalized = SensingMath.SpeedFactor(profile.Speed);
            return normalized * cfg.MovementPenalty;
        }

        /// <summary>
        /// Heavier gear is easier to see, v1 <c>:96-100</c>. The 0.1/0.25/0.45 per-weight values
        /// live in <see cref="ArmorUtils.GetTotalStealthPenalty"/> and are v1's; this term only
        /// applies the config weight.
        ///
        /// An item SoM has never catalogued contributes nothing rather than a guessed default -
        /// see the rule-8 argument on <see cref="ArmorUtils.GetTotalStealthPenalty"/>.
        /// </summary>
        private static float ArmorVisibility(Player p, StealthConfigModel cfg)
        {
            float armor = ArmorUtils.GetTotalStealthPenalty(p);
            return armor * cfg.ArmorVisibility;
        }

        /// <summary>
        /// Weather concealment, v1 <c>:102-120</c>. World-global - v1 took no player argument here
        /// either.
        ///
        /// KNOWN QUIRK, PRESERVED: the terms stack. An environment named "Mistlands_rain" contains
        /// both "rain" and "mist", so it collects <c>WeatherVisReduction + FogVisReduction +
        /// fogDensity * FogVisReduction</c> - up to a full 1.0, i.e. total invisibility (survey
        /// §1). Conversely vanilla's "ThunderStorm" contains neither substring and counts as clear
        /// weather. Both follow from the name-substring classification in
        /// <see cref="EnvironmentUtils"/>, which documents the vanilla-flag replacement
        /// (<c>EnvSetup.m_isWet</c>) and why swapping to it is a 2.1 behaviour change.
        ///
        /// The three weather queries are now bit tests against a cached classification instead of
        /// three <c>ToLowerInvariant()</c> allocations per call (survey §9E).
        /// </summary>
        private static float WeatherReduction(StealthConfigModel cfg)
        {
            float reduction = 0f;

            // Rain/snow reduces visibility
            if (EnvironmentUtils.IsRaining() || EnvironmentUtils.IsSnowing())
                reduction += cfg.WeatherVisReduction;

            // Fog/mist reduces visibility further (scales with density)
            if (EnvironmentUtils.IsMisty())
                reduction += cfg.FogVisReduction;

            // Apply fog density as a continuous modifier
            float fogDensity = EnvironmentUtils.GetFogDensity();
            if (fogDensity > FogEpsilon)
                reduction += fogDensity * cfg.FogVisReduction;

            return SensingMath.Clamp01(reduction);
        }
    }
}
