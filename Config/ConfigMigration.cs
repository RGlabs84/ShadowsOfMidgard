using System;
using System.IO;
using BepInEx.Configuration;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Schema versioning for the TOML config file, in the shape Fatty uses for its food-data
    /// store (libs-Tools\IMPLEMENTATIONS\Fatty.md, "JSON Food-Data Store + Version Migration
    /// System"). Same eight-step recipe, applied to a .cfg instead of a .json.
    ///
    /// THE PROBLEM THIS SOLVES. A config key's NAME staying the same does not mean its MEANING
    /// stayed the same. When a setting's units, coordinate space or reference point change
    /// between versions, the old number in the user's file is not a preference any more - it is
    /// garbage that happens to parse. BepInEx has no notion of this: it will happily load a v1
    /// number into a v2 setting and the user will never be told. So SoM stamps a schema version
    /// into the file and, when it is behind, re-defaults exactly the keys whose meaning changed.
    ///
    /// WHAT IT DELIBERATELY DOES NOT DO. It never rewrites the file wholesale, and it never
    /// touches a value that a current key still reads. Somebody who spent an evening tuning
    /// detection thresholds keeps every one of them across a migration that only changed what
    /// "EyePosX" is measured from. Blowing the file away would be far easier to write and is the
    /// reason most mods simply do not migrate at all.
    ///
    /// IT DOES, HOWEVER, MAKE THE FILE CURRENT IN BOTH DIRECTIONS. Re-defaulting a key whose
    /// meaning moved is only half of that; a layout that still carries dozens of keys no build
    /// reads is not current either, and it is actively harmful - the dead copies sit next to the
    /// live ones under near-identical section names, so a user editing the file by hand has even
    /// odds of tuning a setting that cannot be read. <see cref="PurgeOrphans"/> is the other half,
    /// and unlike the version steps it needs no changelog entry and no list of key names.
    ///
    /// ORDERING IS LOAD-BEARING, IN BOTH DIRECTIONS, AND THE TWO ARE OPPOSITES:
    ///   <see cref="Begin"/>        BEFORE any Bind - it has to remove a stale key from the file's
    ///                              pending values before the real Bind reads it.
    ///   <see cref="Complete"/>     after every Bind - the version stamp is the record that the
    ///                              re-created keys exist.
    ///   <see cref="PurgeOrphans"/> LAST OF ALL - "nothing binds this" is only true once
    ///                              everything that binds has bound.
    /// </summary>
    public static class ConfigMigration
    {
        /// <summary>
        /// The config schema version this build writes. This doc comment is the migration
        /// changelog - every bump gets a line saying what changed and why the old value could
        /// not simply be carried forward.
        ///
        ///   1 = the v1.x layout (1.0.0 through 1.9.x). Sections "1 - Systems" through
        ///       "9 - Debug" plus "UI". No "0 - General"/"Lock Configuration" entry, so
        ///       ServerSync's IsLocked was permanently false and ANY client could broadcast its
        ///       own values server-wide. ModRequired was false, so a vanilla client could join.
        ///       No AcceptableValueRange on any entry. Files written by any 1.x build report
        ///       this version, because they carry no "0 - Meta"/"ConfigVersion" key at all.
        ///
        ///   2 = v2.0. "1 - Systems"/"EnableStealthOverride" added as the master switch;
        ///       ModRequired flipped to true; the lock entry became real, so the server now
        ///       genuinely owns every synced value. None of those three invalidate a stored
        ///       number - they are new keys or handshake behaviour. What DOES invalidate stored
        ///       numbers is the HUD move: v1 stood up its own DontDestroyOnLoad Canvas whose
        ///       widgets defaulted to centre anchors, so "EyePosX = 80" meant 80 px right of
        ///       SCREEN CENTRE. v2 parents the HUD under Valheim's own Hud root and inherits its
        ///       anchoring, so the same 80 means something else entirely and a v1 position can
        ///       put a widget off-screen with no way for the user to find it and drag it back.
        ///       Those four position keys - and only those four - are re-defaulted.
        ///
        ///   3 = v1.9.15. "9 - Debug"/ShowPatchSaga changed meaning and default. It used to mean
        ///       "log the Harmony patch roll call" and shipped ON; it now forces BOTH full startup
        ///       tables - the capability probe's twenty-five rows as well as the patch list - and
        ///       ships OFF, because on a healthy launch each of those tables is now summarised in
        ///       one line. A stored `true` from a v2 file is not consent to the new behaviour, it
        ///       is the old default that nobody ever changed, so it is re-defaulted. Failures still
        ///       print in full whatever it is set to, which is why quietening success costs nothing.
        ///
        ///   4 = v2.0.4. "UI"/AllowDrag flipped from off to on, and its meaning narrowed. It used
        ///       to be the ONLY thing standing between the widgets and pointer input, so off -
        ///       the default - meant the HUD could never be dragged at all, which testers read as
        ///       "stuck". (The raycast route it gated also proved unreliable: a pointer event
        ///       reaches a widget under the vanilla HUD canvas only when no other GUI takes the
        ///       raycast first, which differs from menu to menu. Dragging is now polled - see
        ///       StealthGem.PollDrag - and the widgets are never raycast targets, so the
        ///       click-eating that justified the off default is structurally impossible.) The
        ///       switch is just a position lock now. A stored `false` is the old default nobody
        ///       chose - carrying it forward would keep every existing file stuck - so it is
        ///       re-defaulted, exactly like ShowPatchSaga in step 3.
        ///
        ///   5 = v2.1.0. "2 - StealthBrain"/SearchDuration default 4 -> 5 s (the owner, 2026-11-29). Until 2.1.0
        ///       detection decay ended every search after ~2 s whatever this said, so a stored 4 is the old default
        ///       nobody could even feel, not a choice: it is re-defaulted. Any other stored value was tuned by
        ///       hand and is kept.
        /// </summary>
        public const int CurrentConfigVersion = 5;

        // "0 - Meta" rather than folding into "0 - General": the general section is where the
        // user's own settings live, and this is bookkeeping about the file itself.
        private const string MetaSection = "0 - Meta";
        private const string VersionKey = "ConfigVersion";

        /// <summary>
        /// The stored schema version. UNSYNCED on purpose - it describes the layout of THIS
        /// file on THIS machine. A server pushing its own file's version number to a client
        /// would either suppress a migration the client needs or trigger one it does not.
        /// </summary>
        public static ConfigEntry<int> Version { get; private set; }

        /// <summary>The version that was on disk at startup. Diagnostics only.</summary>
        public static int LoadedVersion { get; private set; } = CurrentConfigVersion;

        private static bool _begun;

        // Set once a migration's mutations have been applied, cleared once the new version
        // number has been written back. While it is true the file on disk still says the OLD
        // version, which is exactly what makes a crash mid-migration retry cleanly.
        private static bool _stampPending;

        /// <summary>
        /// Detects and applies any pending migration. Call BEFORE binding anything else.
        /// Never throws: a config that fails to migrate is still a config, and refusing to load
        /// is a worse outcome than one setting left at a stale value.
        /// </summary>
        public static void Begin(ConfigFile file)
        {
            if (file == null || _begun) return;
            _begun = true;

            try
            {
                string path = file.ConfigFilePath;

                // Sampled BEFORE the first Bind. BepInEx's ConfigFile is constructed with
                // saveOnInit false, so the .cfg does not exist until something binds - and the
                // very first Bind below writes it. Read this one line later and every launch
                // looks like an upgrade from v1.
                bool existed = File.Exists(path);

                // The default is chosen from that fact rather than being a fixed literal, and
                // this is the whole "sniff the pre-versioning shape" step of the recipe. A file
                // that exists but has no ConfigVersion key was written by a 1.x build, so its
                // schema is 1. No file at all is a fresh install, whose schema is by definition
                // current. If the key IS present its stored value wins over the default either
                // way, so this only ever decides the two cases above.
                Version = file.Bind(MetaSection, VersionKey, existed ? 1 : CurrentConfigVersion,
                    new ConfigDescription(
                        "Schema version of this config file. Maintained by Shadows of Midgard - do not edit. " +
                        "When the mod's schema moves ahead of this number, the file is backed up to " +
                        "ShadowsOfMidgard.cfg.bak and only the settings whose MEANING changed are reset to " +
                        "their new defaults. Everything you have tuned is left alone.",
                        new AcceptableValueRange<int>(1, CurrentConfigVersion)));

                LoadedVersion = Version.Value;

                // Fresh install, or already current. A fresh install is NOT a migration: the
                // Bind above has stamped the current version and there is nothing to say about
                // it. Announcing "migrated" on somebody's first launch is how a user learns to
                // ignore the log.
                if (LoadedVersion >= CurrentConfigVersion) return;

                // Back up BEFORE mutating anything. If the migration itself is what corrupts the
                // file, the copy has to already exist.
                string backup = path + ".bak";
                try
                {
                    File.Copy(path, backup, overwrite: true);
                }
                catch (Exception ex)
                {
                    ShadowsOfMidgard.Log?.LogError(
                        $"[SoM] Could not back up '{path}' before migrating ({ex.Message}). Migrating anyway - " +
                        "only settings whose meaning changed are touched, so the risk is bounded.");
                }

                ShadowsOfMidgard.Log?.LogWarning(
                    $"[SoM] Migrating config from schema v{LoadedVersion} to v{CurrentConfigVersion}. " +
                    $"A copy of your existing file is at '{backup}'. " +
                    $"{DescribeMigration(LoadedVersion)} " +
                    "Every other setting keeps the value you gave it.");

                // Stepwise, so a user upgrading from an old build gets every intermediate
                // migration applied in order rather than only the last one.
                for (int from = LoadedVersion; from < CurrentConfigVersion; from++)
                    ApplyStep(file, from);

                _stampPending = true;
            }
            catch (Exception ex)
            {
                // _stampPending stays false, so the file still reports the old version and the
                // whole migration is retried next launch.
                ShadowsOfMidgard.Log?.LogError(
                    $"[SoM] Config migration failed and will be retried on the next launch: {ex}");
            }
        }

        /// <summary>
        /// Writes the new schema version back and saves. Call LAST, after every Bind has run.
        ///
        /// This is the point of the whole exercise (Fatty recipe step 7). The version number is
        /// the record that the migration finished, so it may only be written once the binds that
        /// re-create the removed keys at their new defaults have actually happened. Stamping it
        /// inside <see cref="Begin"/> would mean a crash between the two left a file that says
        /// "migrated" while still holding half the old layout - a state nothing can detect or
        /// repair afterwards.
        /// </summary>
        public static void Complete(ConfigFile file)
        {
            if (file == null || !_stampPending || Version == null) return;

            try
            {
                Version.Value = CurrentConfigVersion;
                file.Save();
                _stampPending = false;
                ShadowsOfMidgard.Log?.LogInfo(
                    $"[SoM] Config migration to schema v{CurrentConfigVersion} complete.");
            }
            catch (Exception ex)
            {
                ShadowsOfMidgard.Log?.LogError(
                    $"[SoM] Config migration applied but the new schema version could not be saved " +
                    $"({ex.Message}). It will run again on the next launch, which is harmless.");
            }
        }

        // One case per version transition. Each case names the keys whose MEANING changed; keys
        // that were merely added need nothing here, because Bind creates them at their default
        // on its own.
        private static void ApplyStep(ConfigFile file, int fromVersion)
        {
            switch (fromVersion)
            {
                case 1:
                    // The four HUD positions. See the CurrentConfigVersion changelog: v1 stored
                    // them relative to screen centre on SoM's own canvas, v2 stores them in
                    // Valheim's Hud space. Nothing sensible can be computed from the old number,
                    // and leaving it strands a widget off-screen where it cannot be dragged back.
                    Forget(file, "UI", "EyePosX");
                    Forget(file, "UI", "EyePosY");
                    Forget(file, "UI", "NoisePosX");
                    Forget(file, "UI", "NoisePosY");
                    break;

                case 2:
                    // ShowPatchSaga. A stored `true` written against the v2 meaning ("log the patch
                    // list") is not a request for the v3 behaviour ("print both full startup tables
                    // even on success") - it is the OLD default, which every file has simply because
                    // nobody turned it off. Carrying it forward would hand the widened switch to
                    // every existing user at once, which is the precise opposite of the change.
                    //
                    // This is the case the whole mechanism exists for: same key, same type, same
                    // literal value, different meaning. Dropped so the v3 Bind re-creates it at its
                    // new default of false. Anyone who genuinely wants the tables turns it back on
                    // and that choice then survives every later migration, because from v3 onward a
                    // stored true means what it says.
                    Forget(file, "9 - Debug", "ShowPatchSaga");
                    break;

                case 3:
                    // AllowDrag. A stored `false` was the v3 default that nobody ever changed, not
                    // a decision to lock the HUD - under v3 semantics it was the only way the
                    // widgets worked at all without eating menu clicks. v4 moved that protection
                    // to the cursor-lock gate, so the old value would only preserve the "stuck"
                    // behaviour it existed to cause. Anyone who genuinely wants the HUD locked
                    // turns it off again, and from v4 onward a stored false means what it says.
                    Forget(file, "UI", "AllowDrag");
                    break;

                case 4:
                    // SearchDuration 4 -> 5 s, and only where the file still holds the old default.
                    ForgetIfStored(file, "2 - StealthBrain", "SearchDuration", 4f);
                    break;
            }
        }

        // User-facing summary of what a step will do, so the warning line names the damage
        // instead of saying "some settings were reset".
        private static string DescribeMigration(int fromVersion)
        {
            switch (fromVersion)
            {
                case 1:
                    return "The stealth gem and noise meter positions are reset, because the HUD now lives " +
                           "inside Valheim's own interface and your saved coordinates were measured from " +
                           "the middle of the screen instead. Drag them where you want them once more.";
                case 2:
                    return "'ShowPatchSaga' is reset to off. It used to print the list of applied patches; " +
                           "it now prints the full startup tables, which a healthy launch reports in one " +
                           "line each instead. Anything that FAILS is still reported in full either way.";
                case 3:
                    return "'AllowDrag' is reset to on. The stealth gem and noise meter are now draggable " +
                           "whenever a menu has freed the mouse cursor, and they never block or swallow " +
                           "mouse clicks. Turn it back off if you want the HUD locked in place.";
                case 4:
                    return "'SearchDuration' moves from 4 to 5 seconds if you had left it at 4: creatures that lose " +
                           "you now really search your last known position for that long. A value you set yourself is kept.";
                default:
                    return "Settings whose meaning changed are reset to their new defaults.";
            }
        }

        // =====================================================================
        // THE ORPHAN PURGE - version-independent, and deliberately so
        // =====================================================================

        /// <summary>
        /// Deletes every key left in the file that nothing binds. Call AFTER every Bind has run.
        ///
        /// =====================================================================================
        /// WHY THIS IS NOT AN ApplyStep CASE
        /// =====================================================================================
        /// A dead key is not a version-1-to-2 event. It is a standing invariant - "once Init has
        /// bound everything, the file should contain nothing else" - and expressing it as a
        /// migration step would mean enumerating, by hand, every key name every past layout ever
        /// used, and remembering to add a new case every time a section is renamed. That list is
        /// unmaintainable by construction: it has to describe layouts that predate the versioning
        /// scheme, which is exactly the population it cannot enumerate. Worse, it only ever cleans
        /// up what somebody remembered to write down.
        ///
        /// Asking the file instead needs no list and no version number. Anything still orphaned
        /// after the binds is dead by definition, whatever it is called and whichever build wrote
        /// it, including builds that do not exist yet.
        ///
        /// =====================================================================================
        /// THE PRECONDITION. IF YOU BREAK THIS, THIS METHOD DELETES USER SETTINGS.
        /// =====================================================================================
        /// Every Bind in SOMConfig.Init must be UNCONDITIONAL and must have already run. That is
        /// true today - BindLock, BindSynced and BindLocal are straight-line, with no feature gate
        /// and no branch, and nothing anywhere else in the mod calls file.Bind. It is what makes
        /// "still orphaned" mean "unreachable" rather than "not bound YET".
        ///
        /// SO: IF YOU EVER ADD A CONDITIONALLY-BOUND CONFIG KEY - one bound only when some feature
        /// is enabled, or bound lazily from a UI drag handler, or bound by a second plugin sharing
        /// this file - THIS METHOD WILL DELETE IT the first time that condition is false. Bind it
        /// unconditionally and gate its EFFECT instead, which is what the rest of SoM does.
        ///
        /// =====================================================================================
        /// WHY REFLECTION, AND HOW LITTLE OF IT THERE IS
        /// =====================================================================================
        /// BepInEx parses unrecognised lines into an internal orphan table and there is no public
        /// way to enumerate it - ConfigFile's public surface only exposes BOUND entries, so a
        /// caller can ask "is this key present" but never "what else is in there". Discovery is
        /// therefore reflection, and discovery is ALL it is: the read yields nothing but key names,
        /// and every mutation goes through <see cref="Forget"/>, which is public API only.
        ///
        /// A BepInEx that renames the member makes this a no-op, never a throw. That is the right
        /// failure: the cost of not purging is a tidier file we did not get.
        ///
        /// =====================================================================================
        /// WHY IT SAVES ITSELF
        /// =====================================================================================
        /// <see cref="Complete"/> only saves when a migration was pending, and a file can need
        /// purging on a launch where no migration runs at all - which is in fact the common case,
        /// since the crud outlives the version bump that stranded it. Saving here, and only when
        /// something was actually removed, keeps an ordinary launch free of write churn.
        /// </summary>
        public static void PurgeOrphans(ConfigFile file)
        {
            if (file == null) return;

            try
            {
                System.Collections.IDictionary orphans = FindOrphanTable(file);
                if (orphans == null || orphans.Count == 0) return;

                // SNAPSHOT FIRST. Forget() binds each key to consume it, and that bind REMOVES the
                // entry from this very table - so iterating it directly while calling Forget would
                // mutate the collection under its own enumerator.
                var dead = new System.Collections.Generic.List<ConfigDefinition>(orphans.Count);
                foreach (object key in orphans.Keys)
                {
                    if (key is ConfigDefinition def) dead.Add(def);
                }

                if (dead.Count == 0) return;

                // Forget() binds each key to consume its orphaned text, and BepInEx saves the whole
                // file on every Bind while SaveOnConfigSet is on - which would rewrite a 12 KB file
                // once per dead key. Suppressed across the batch and restored in the finally, so
                // the single explicit Save below is the only write. Restored even on a throw:
                // leaving it off would silently stop persisting every later config change in the
                // session, which is a far worse bug than the one being fixed.
                var sections = new System.Collections.Generic.SortedSet<string>(StringComparer.Ordinal);
                bool saveOnSet = file.SaveOnConfigSet;

                try
                {
                    file.SaveOnConfigSet = false;

                    for (int i = 0; i < dead.Count; i++)
                    {
                        Forget(file, dead[i].Section, dead[i].Key);
                        sections.Add(dead[i].Section);
                    }
                }
                finally
                {
                    file.SaveOnConfigSet = saveOnSet;
                }

                file.Save();

                // Named, not counted. "36 settings removed" reads as data loss; naming the sections
                // lets somebody who recognises one go and look in the .bak. The backup only exists
                // if a migration made one this launch, which is why the line says where the values
                // went rather than promising a file.
                ShadowsOfMidgard.Log?.LogInfo(
                    $"[SoM] Tidied {dead.Count} setting(s) out of the config file that no longer exist in " +
                    $"this version, from: {string.Join(", ", new System.Collections.Generic.List<string>(sections).ToArray())}. " +
                    "They were left behind by an older layout and had no effect on anything - the live " +
                    "settings are the numbered sections. Nothing you can currently change was touched.");
            }
            catch (Exception ex)
            {
                // A file that could not be tidied is a file with some dead lines in it, which is
                // where it started. Never worth failing a launch over.
                ShadowsOfMidgard.Log?.LogWarning(
                    $"[SoM] Could not tidy stale keys out of the config file ({ex.Message}). Harmless - " +
                    "they are inert either way.");
            }
        }

        /// <summary>
        /// The internal orphan table on a <see cref="ConfigFile"/>, or null if this BepInEx does not
        /// have one under a name we know.
        ///
        /// Property first, then field, because which of the two it is has changed across BepInEx
        /// versions and both spellings cost one lookup. Returned as the NON-generic
        /// <see cref="System.Collections.IDictionary"/> that every <c>Dictionary&lt;,&gt;</c>
        /// implements, so nothing here depends on the table's value type - only on its keys being
        /// <see cref="ConfigDefinition"/>, which is checked at the use site rather than assumed.
        /// </summary>
        private static System.Collections.IDictionary FindOrphanTable(ConfigFile file)
        {
            const System.Reflection.BindingFlags Flags =
                System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Public;

            Type t = typeof(ConfigFile);

            System.Reflection.PropertyInfo prop = t.GetProperty("OrphanedEntries", Flags);
            if (prop != null && prop.CanRead)
                return prop.GetValue(file, null) as System.Collections.IDictionary;

            System.Reflection.FieldInfo field = t.GetField("OrphanedEntries", Flags);
            if (field != null)
                return field.GetValue(file) as System.Collections.IDictionary;

            return null;
        }

        /// <summary>
        /// Drops a key so that the Bind which follows re-creates it at the new default.
        ///
        /// HOW THIS WORKS, because it is not obvious. BepInEx parses the whole .cfg at
        /// construction into an internal orphan table keyed by (section, key), holding the raw
        /// text. Bind&lt;T&gt; looks the definition up there, and if it finds it, feeds the raw
        /// text to the new entry INSTEAD of the default. So removing the bound entry alone
        /// achieves nothing - the stale text is still waiting in the orphan table.
        ///
        /// That table is internal to BepInEx, and BepInEx is not publicized, so reaching it
        /// directly would mean reflection into a private member of a third-party assembly. It is
        /// not necessary: binding the key as a string CONSUMES the orphaned text (every raw TOML
        /// value is valid as a string, so this cannot fail on type), and Remove then discards
        /// the throwaway entry. The real Bind later finds neither an entry nor an orphan and
        /// falls through to its default, which is exactly the wanted outcome, using only public
        /// API that BepInEx cannot quietly change under us.
        /// </summary>
        /// <summary>Forgets a stored key only when its stored text parses to <paramref name="oldDefault"/>, so a
        /// hand-tuned value survives a default change.</summary>
        private static void ForgetIfStored(ConfigFile file, string section, string key, float oldDefault)
        {
            try
            {
                var def = new ConfigDefinition(section, key);
                string stored = null;
                if (file.ContainsKey(def)) stored = file[def].GetSerializedValue();
                else
                {
                    System.Collections.IDictionary orphans = FindOrphanTable(file);
                    if (orphans != null && orphans.Contains(def)) stored = orphans[def] as string;
                }
                if (stored == null) return;   // never written: the new default applies anyway
                if (float.TryParse(stored.Trim(), System.Globalization.NumberStyles.Float,
                                   System.Globalization.CultureInfo.InvariantCulture, out float v) &&
                    Math.Abs(v - oldDefault) < 0.0001f)
                    Forget(file, section, key);
            }
            catch (Exception ex)
            {
                ShadowsOfMidgard.Log?.LogWarning($"[SoM] Could not check [{section}] {key} during migration; left as it is. {ex.Message}");
            }
        }

        private static void Forget(ConfigFile file, string section, string key)
        {
            try
            {
                var def = new ConfigDefinition(section, key);

                // Already bound this session (nothing should be, since Begin runs first, but a
                // second Init or another plugin sharing the file would do it). The orphaned text
                // was consumed by that bind, so dropping the entry is enough - and we must not
                // re-Bind it as a string, which would throw an InvalidCastException against the
                // existing entry's real type.
                if (!file.ContainsKey(def))
                    file.Bind(section, key, string.Empty, ConfigDescription.Empty);

                file.Remove(def);
            }
            catch (Exception ex)
            {
                // A single key that refuses to be reset is not worth abandoning the migration
                // for - the remaining keys still need resetting, and _stampPending stays true so
                // the version does advance. Say which one, loudly, so it can be deleted by hand.
                ShadowsOfMidgard.Log?.LogError(
                    $"[SoM] Could not reset stale config key [{section}] {key} during migration; " +
                    $"delete that line from the .cfg by hand if it misbehaves. Reason: {ex.Message}");
            }
        }
    }
}
