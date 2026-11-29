using System.Collections.Generic;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Every ZDO key Shadows of Midgard reads or writes, in one place, with its cached
    /// <see cref="StringExtensionMethods.GetStableHashCode"/>.
    ///
    /// This is the cross-mod contract surface. The string names are permanent: sibling mods
    /// (MistsofAvalor, DvergrAllies) write some of them from their own source with no
    /// assembly reference to SoM, so renaming one silently breaks a mod we cannot recompile.
    ///
    /// WHY THE HASHES ARE CACHED. ZDO's fast accessors take an int hash; the string overloads
    /// re-hash on every call. Caching them once here keeps the per-creature replication path
    /// off the string hasher without scattering GetStableHashCode() through the codebase.
    ///
    /// WHY <see cref="AssertNoVanillaCollision"/> EXISTS. SoM's keys share one 32-bit hash
    /// space with roughly 700 vanilla ZDOVars.s_* keys. A collision is not a compile error and
    /// not a runtime exception - it is SoM and the base game silently reading and writing each
    /// other's field on the same ZDO. The assertion runs once at startup and logs loudly.
    /// </summary>
    public static class SoMKeys
    {
        // -----------------------------------------------------------------------------
        // TIER 0 - the original boolean. FROZEN. Written by MistsofAvalor 0.1.2+ and
        // DvergrAllies from their own source as a bare string literal.
        // -----------------------------------------------------------------------------

        /// <summary>int, 1 = this creature opts out of SoM entirely and uses vanilla AI.</summary>
        public const string Exempt = "SoMStealthExempt";

        // -----------------------------------------------------------------------------
        // TIER 1 - per-creature directives. All optional, all default to "no opinion".
        // Absent key == SoM behaves normally. A consumer only writes the ones it cares about.
        // -----------------------------------------------------------------------------

        /// <summary>int, 1 = hold this creature at Alerted or above regardless of sensing.</summary>
        public const string ForceAlert = "SoM_ForceAlert";

        /// <summary>int, 1 = skip the line-of-sight cast for this creature. The ONLY sanctioned
        /// way to bypass LOS; SoM never infers it from alertness.</summary>
        public const string IgnoreLoS = "SoM_IgnoreLoS";

        /// <summary>float, multiplier on this creature's effective sense ranges. 1 = unchanged.
        /// Clamped to [0.1, 10] on read; a value of 0 or negative reads as "no opinion".</summary>
        public const string SenseRangeMul = "SoM_SenseRangeMul";

        /// <summary>string, names a registered AI profile in the ProfileTable. Empty = default.</summary>
        public const string Profile = "SoM_Profile";

        // -----------------------------------------------------------------------------
        // TIER 2 - SoM's own replicated state. Owner-written, everyone-readable.
        // -----------------------------------------------------------------------------

        /// <summary>byte[], the per-creature track digest. See TrackDigest for the layout.
        /// ONE field, not N scalars: every ZDO.Set bumps the data revision and
        /// ZDO.Serialize resends the whole field set, so N fields is N times the churn.</summary>
        public const string Digest = "SoM_Digest";

        /// <summary>int, set by the owner to <see cref="ContractVersion"/> once SoM has actually
        /// evaluated this creature. Lets a consumer confirm SoM reached the creature without
        /// reflection-probing SoM's types or guessing from timing.</summary>
        public const string Ack = "SoM_Ack";

        /// <summary>byte[], the per-PLAYER stealth-metrics blob, written by each peer onto its own
        /// player's ZDO and read by the server's telemetry sweep. See StealthMetrics for the
        /// layout. On a PLAYER ZDO rather than an RPC because the player ZDO already replicates to
        /// the server continuously (position churns it every frame), so one more rarely-written
        /// field rides for free where a new RPC would be a whole second wire surface.</summary>
        public const string Metrics = "SoM_Metrics";

        /// <summary>
        /// The interop contract version written into <see cref="Ack"/>.
        ///   1 = v1.x. Only <see cref="Exempt"/> existed; nothing was ever acknowledged.
        ///   2 = v2.0. Tiered directives, the byte[] digest, and the Ack itself.
        /// Bump ONLY when the meaning of an existing key changes. Adding a new key does not
        /// bump it - a consumer detects a new key by writing it and seeing it honoured.
        /// </summary>
        public const int ContractVersion = 2;

        // -----------------------------------------------------------------------------
        // Cached stable hashes.
        // -----------------------------------------------------------------------------

        public static readonly int ExemptHash = Exempt.GetStableHashCode();
        public static readonly int ForceAlertHash = ForceAlert.GetStableHashCode();
        public static readonly int IgnoreLoSHash = IgnoreLoS.GetStableHashCode();
        public static readonly int SenseRangeMulHash = SenseRangeMul.GetStableHashCode();
        public static readonly int ProfileHash = Profile.GetStableHashCode();
        public static readonly int DigestHash = Digest.GetStableHashCode();
        public static readonly int AckHash = Ack.GetStableHashCode();
        public static readonly int MetricsHash = Metrics.GetStableHashCode();

        private static bool _collisionChecked;

        /// <summary>
        /// Verifies no SoM key collides with another SoM key or with a vanilla ZDOVars key.
        /// Called once from plugin Awake. Never throws - a collision is logged as an error and
        /// the mod continues, because refusing to load is a worse outcome than one wrong field.
        /// </summary>
        public static void AssertNoVanillaCollision()
        {
            if (_collisionChecked) return;
            _collisionChecked = true;

            try
            {
                var ours = new Dictionary<int, string>
                {
                    { ExemptHash, Exempt },
                    { ForceAlertHash, ForceAlert },
                    { IgnoreLoSHash, IgnoreLoS },
                    { SenseRangeMulHash, SenseRangeMul },
                    { ProfileHash, Profile },
                    { DigestHash, Digest },
                    { AckHash, Ack },
                    { MetricsHash, Metrics },
                };

                // Self-collision. Seven keys, so this is a formality - but a future key added
                // without checking is exactly the kind of thing that lands unnoticed.
                var seen = new Dictionary<int, string>();
                foreach (var kv in ours)
                {
                    if (seen.TryGetValue(kv.Key, out string other))
                        ShadowsOfMidgard.Log?.LogError(
                            $"[SoMKeys] KEY COLLISION between SoM's own keys '{other}' and '{kv.Value}' (hash {kv.Key}). One will overwrite the other on every ZDO.");
                    else
                        seen[kv.Key] = kv.Value;
                }

                // Vanilla collision. ZDOVars exposes its keys as public static readonly int
                // fields named s_*; reflecting over them is the only way to enumerate the set,
                // and it costs one pass at startup.
                var vanilla = new Dictionary<int, string>();
                var fields = typeof(ZDOVars).GetFields(
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);

                foreach (var f in fields)
                {
                    if (f.FieldType != typeof(int)) continue;
                    if (!f.Name.StartsWith("s_")) continue;
                    object v = f.GetValue(null);
                    if (v is int hash) vanilla[hash] = f.Name;
                }

                int collisions = 0;
                foreach (var kv in ours)
                {
                    if (vanilla.TryGetValue(kv.Key, out string vanillaName))
                    {
                        collisions++;
                        ShadowsOfMidgard.Log?.LogError(
                            $"[SoMKeys] KEY COLLISION: SoM key '{kv.Value}' hashes to {kv.Key}, the same as vanilla ZDOVars.{vanillaName}. " +
                            "SoM and the base game are now reading and writing the same ZDO field. Rename the SoM key.");
                    }
                }

                if (collisions == 0)
                    ShadowsOfMidgard.Log?.LogInfo(
                        $"[SoMKeys] {ours.Count} keys checked against {vanilla.Count} vanilla ZDOVars keys - no collisions. Contract v{ContractVersion}.");
            }
            catch (System.Exception ex)
            {
                // Reflection over ZDOVars is the only failure mode here and it is not worth
                // taking the mod down for. Say so and move on.
                ShadowsOfMidgard.Log?.LogWarning($"[SoMKeys] Could not run the key collision check: {ex.Message}");
            }
        }
    }
}
