using System;
using BepInEx.Configuration;
using ServerSync;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// One call per config entry, doing all five things a config entry needs: bind it, register
    /// it with ServerSync (or deliberately not), clamp it, push the initial value into the POCO
    /// snapshot, and push every later change.
    ///
    /// WHY THIS TYPE EXISTS. v1's SOMConfig repeated a three-line bind/assign/subscribe block
    /// thirty-four times - 102 of the file's 224 lines. The min and max literals were written
    /// TWICE per entry (once for the initial clamp, once inside the change handler), giving 68
    /// independent chances for the two clamps to disagree with each other, and nothing enforced
    /// that they matched. Here min and max are parameters: they are written once and used for
    /// both the runtime clamp and the AcceptableValueRange in the description, so the two
    /// physically cannot diverge.
    ///
    /// WHY THE RANGE GOES IN THE ConfigDescription. v1 bound every entry with a bare string
    /// description and zero AcceptableValueRange, so ConfigurationManager rendered all 43 as
    /// free-text boxes and the clamp existed only inside SoM. With a range present BepInEx
    /// clamps in the ConfigEntry.Value setter itself, which means a value arriving from a
    /// ServerSync push is checked on arrival too, not just at file load.
    ///
    /// WHY <paramref name="sync"/> IS AN ORDINARY PARAMETER. Passing null at the call site is
    /// the explicit, greppable declaration that an entry is client-local. In v1, sync-ness was
    /// implied by whether the author remembered to wrap the Bind call in AddConfigEntry, and
    /// nothing recorded the intent anywhere queryable.
    /// </summary>
    internal static class Binder
    {
        // ServerSync's AddConfigEntry reaches into a BepInEx compiler-generated field by name
        // ("<Tags>k__BackingField" on ConfigDescription). If BepInEx ever renames it, that call
        // throws on the FIRST synced bind. In v1 that would have taken SOMConfig.Active down
        // with it and left every creature seeing perfectly forever. Here the Bind has already
        // happened by the time we try to register, so the worst case is a mod that works with
        // client-local values instead of a mod that does not work at all. Logged once - thirty
        // identical stack traces help nobody.
        private static bool _syncFailureReported;

        /// <summary>
        /// Binds a float. <paramref name="min"/>/<paramref name="max"/> feed both the clamp and
        /// the AcceptableValueRange. <paramref name="apply"/> is the push into the POCO; pass
        /// null for an entry whose ConfigEntry is itself the storage (UI placement, debug flags).
        /// </summary>
        internal static ConfigEntry<float> F(
            ConfigFile file, ConfigSync sync, string section, string key,
            float def, float min, float max, string desc, Action<float> apply = null)
        {
            ConfigEntry<float> e = BindCore(file, sync, section, key, def,
                new AcceptableValueRange<float>(min, max), desc);

            if (apply == null) return e;

            void Push()
            {
                try { apply(Sanitize(e.Value, min, max)); }
                catch (Exception ex) { ReportApplyFailure(section, key, ex); }
            }

            // Subscribe first, then push. If the push throws, the subscription still exists and
            // a later edit can correct the value; the other order leaves the entry permanently
            // detached from the snapshot.
            e.SettingChanged += (_, _) => Push();
            Push();
            return e;
        }

        /// <summary>Binds an int. Same contract as <see cref="F"/>.</summary>
        internal static ConfigEntry<int> I(
            ConfigFile file, ConfigSync sync, string section, string key,
            int def, int min, int max, string desc, Action<int> apply = null)
        {
            ConfigEntry<int> e = BindCore(file, sync, section, key, def,
                new AcceptableValueRange<int>(min, max), desc);

            if (apply == null) return e;

            void Push()
            {
                try { apply(Mathf.Clamp(e.Value, min, max)); }
                catch (Exception ex) { ReportApplyFailure(section, key, ex); }
            }

            e.SettingChanged += (_, _) => Push();
            Push();
            return e;
        }

        /// <summary>Binds a bool. No range - a bool cannot be out of range.</summary>
        internal static ConfigEntry<bool> B(
            ConfigFile file, ConfigSync sync, string section, string key,
            bool def, string desc, Action<bool> apply = null)
        {
            ConfigEntry<bool> e = BindCore(file, sync, section, key, def, null, desc);

            if (apply == null) return e;

            void Push()
            {
                try { apply(e.Value); }
                catch (Exception ex) { ReportApplyFailure(section, key, ex); }
            }

            e.SettingChanged += (_, _) => Push();
            Push();
            return e;
        }

        // The bind itself is public BepInEx API and does not fail in practice, so it is NOT
        // wrapped - a throw here means the section or key is malformed, which is a programming
        // error that should be loud during development rather than swallowed into a config that
        // silently lacks an entry. Only the ServerSync registration, which depends on BepInEx
        // internals, is defended.
        private static ConfigEntry<T> BindCore<T>(
            ConfigFile file, ConfigSync sync, string section, string key,
            T def, AcceptableValueBase range, string desc)
        {
            ConfigEntry<T> entry = file.Bind(section, key, def, new ConfigDescription(desc, range));

            if (sync != null)
            {
                try
                {
                    sync.AddConfigEntry(entry);
                }
                catch (Exception ex)
                {
                    if (!_syncFailureReported)
                    {
                        _syncFailureReported = true;
                        ShadowsOfMidgard.Log?.LogError(
                            $"[SoM] ServerSync registration failed on [{section}] {key}, so that setting now uses " +
                            $"the LOCAL value instead of the server's. If this is a BepInEx API change it will " +
                            $"affect every synced setting. Further occurrences suppressed. Reason: {ex}");
                    }
                }
            }

            return entry;
        }

        // NaN and Infinity are rejected to the MINIMUM, never the maximum. Every clamped value
        // in this config is a detection strength, a gain rate or a range, and the failure floor
        // is vanilla: a garbage value must never buy the AI more perception than a sane one.
        // (BepInEx's AcceptableValueRange happens to land NaN on the minimum too, because
        // float.CompareTo orders NaN below negative infinity - but that is an implementation
        // detail of a third-party clamp, and this behaviour is load-bearing, so it is asserted
        // here rather than assumed there.)
        private static float Sanitize(float v, float min, float max)
        {
            if (float.IsNaN(v) || float.IsInfinity(v))
                return min;
            return Mathf.Clamp(v, min, max);
        }

        // A throwing apply lambda must not abort the rest of the binding pass. It is also
        // attached to a SettingChanged event that a server can fire at will, so it cannot be
        // allowed to take the mod down from the network side either.
        private static void ReportApplyFailure(string section, string key, Exception ex)
        {
            ShadowsOfMidgard.Log?.LogError($"[SoM] Failed to apply config value [{section}] {key}: {ex}");
        }
    }
}
