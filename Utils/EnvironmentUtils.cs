using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Weather and lighting queries against vanilla's environment manager.
    ///
    /// WHY THIS IS CACHED. v1 answered every one of these by calling
    /// <c>EnvMan.instance.GetCurrentEnvironment()</c> and then <c>.m_name.ToLowerInvariant()</c>
    /// - a fresh string allocation - once per term, per call, per observing AI. The visibility
    /// formula alone calls IsRaining/IsSnowing/IsMisty, so that was three allocations per
    /// GetVisibility, and GetVisibility ran once per (AI, player) pair. The name only changes
    /// when the weather changes, which is a handful of times per in-game day, so the
    /// classification is computed once per change and the queries become a bit test.
    ///
    /// WHY THE CACHE KEY IS AN OBJECT REFERENCE AND NOT THE NAME STRING. Comparing the
    /// EnvSetup reference is a single pointer compare; comparing names would put a string
    /// compare back on the path we are trying to clear. The classification is a pure function
    /// of the name, and strings are immutable, so a same-reference hit can never be stale -
    /// the worst a reference miss can do is recompute an identical answer.
    /// </summary>
    public static class EnvironmentUtils
    {
        // Bit flags, so all three queries share one classification pass.
        private const int FLAG_RAIN = 1 << 0;
        private const int FLAG_SNOW = 1 << 1;
        private const int FLAG_MIST = 1 << 2;

        // The EnvSetup instance the cache was built from. Reference identity only - never
        // dereferenced for anything but the name below, and never compared with Unity's
        // overloaded ==, because EnvSetup is a plain managed class, not a UnityEngine.Object.
        private static EnvSetup _cachedEnv;

        // The m_name instance of that EnvSetup. See Refresh() for why this second level exists.
        private static string _cachedName;

        private static int _flags;

        /// <summary>
        /// Current fog density, clamped to [0,1].
        ///
        /// NOTE for anyone reading this on a dedicated server: RenderSettings.fogDensity is
        /// written only inside EnvMan.SetEnv, which early-returns when Utils.GetMainCamera()
        /// is null (assembly_valheim.decompiled.cs L82399-82403). A headless host therefore
        /// reads Unity's default here forever. That is a low value, i.e. LESS concealment,
        /// so it errs toward vanilla perception rather than past it - which is the direction
        /// the failure floor requires. Left as-is for v1 formula parity; deriving density from
        /// the EnvSetup's per-time-of-day fields is a 2.1 change because it would make the
        /// server and the client disagree about a term they currently share.
        /// </summary>
        public static float GetFogDensity()
        {
            return Mathf.Clamp01(RenderSettings.fogDensity);
        }

        /// <summary>
        /// True when the current environment's name contains "rain".
        ///
        /// KNOWN QUIRK, PRESERVED FROM v1: this is a name substring test, so vanilla's
        /// "ThunderStorm" (L81796) is not counted as rain, while "Mistlands_rain" counts as
        /// both rain and mist and so double-dips the weather reduction. The name-independent
        /// vanilla flag is EnvSetup.m_isWet (L81119), consumed by EnvMan.CalculateWet at
        /// L82103. Swapping to it changes the numbers every existing config was tuned
        /// against, so it is a 2.1 behaviour change, not a v2.0 port fix.
        /// </summary>
        public static bool IsRaining()
        {
            Refresh();
            return (_flags & FLAG_RAIN) != 0;
        }

        /// <summary>True when the current environment's name contains "snow". Same quirk as <see cref="IsRaining"/>.</summary>
        public static bool IsSnowing()
        {
            Refresh();
            return (_flags & FLAG_SNOW) != 0;
        }

        /// <summary>
        /// True when the current environment's name contains "mist". This is a weather
        /// classification only - it is NOT the Mistlands sight gate. Anything that needs to
        /// know whether mist actually blocks a specific line must sample
        /// ParticleMist.IsMistBlocked against the real endpoints and honour BaseAI.m_mistVision.
        /// </summary>
        public static bool IsMisty()
        {
            Refresh();
            return (_flags & FLAG_MIST) != 0;
        }

        /// <summary>Ambient light intensity, clamped to [0,2].</summary>
        public static float GetAmbientLight()
        {
            return Mathf.Clamp(RenderSettings.ambientIntensity, 0f, 2f);
        }

        private static void Refresh()
        {
            // ?. rather than a Unity null check on purpose. GetCurrentEnvironment touches only
            // managed fields (m_forceEnv, m_environments, m_currentEnv), so a destroyed-but-not-
            // yet-collected EnvMan answers harmlessly with the last environment instead of
            // costing a native alive-check on every query.
            EnvSetup env = EnvMan.instance?.GetCurrentEnvironment();

            if (ReferenceEquals(env, _cachedEnv))
                return;

            _cachedEnv = env;

            // Second level, and it is not redundant. During a weather transition EnvMan
            // reassigns m_currentEnv to a FRESH CLONE every FixedUpdate
            // (InterpolateEnvironment, L81783-81797 -> L81833 `a.Clone()`), so the reference
            // check above misses at 20 Hz for the whole transition. The clone copies the
            // destination environment's name by reference (L81834, `envSetup.m_name = b.m_name`),
            // so the name instance is stable across that churn and catches it for one pointer
            // compare. Reference equality on an immutable string can only ever be a false
            // MISS, never a false hit, so this cannot go stale.
            string name = env?.m_name;
            if (ReferenceEquals(name, _cachedName))
                return;

            _cachedName = name;
            _flags = Classify(name);
        }

        private static int Classify(string name)
        {
            // Null environment reads as no weather at all, matching v1's `?? ""` fallback.
            if (string.IsNullOrEmpty(name))
                return 0;

            // OrdinalIgnoreCase instead of v1's ToLowerInvariant().Contains(...): identical
            // result for these ASCII environment names, without the intermediate string. This
            // runs once per weather change, so the point is tidiness rather than throughput -
            // but there is no reason to allocate at all.
            int flags = 0;
            if (name.IndexOf("rain", System.StringComparison.OrdinalIgnoreCase) >= 0) flags |= FLAG_RAIN;
            if (name.IndexOf("snow", System.StringComparison.OrdinalIgnoreCase) >= 0) flags |= FLAG_SNOW;
            if (name.IndexOf("mist", System.StringComparison.OrdinalIgnoreCase) >= 0) flags |= FLAG_MIST;
            return flags;
        }
    }
}
