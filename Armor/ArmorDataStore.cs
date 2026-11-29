using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// The armour classification data store: SoM_ArmorData.json, its version stamp, and the
    /// migration that runs when the classification rules move ahead of the file.
    ///
    /// WHY THIS PATTERN IS HERE. SoM's armour classifier is a heuristic keyword matcher over
    /// item names - exactly like Fatty's food classifier, and with exactly the same two failure
    /// modes. v1 kept its results in a private in-memory Dictionary that was rebuilt from
    /// scratch on every launch (_legacy\Armor\ArmorProfileSystem.cs), which meant:
    ///
    ///   1. A MIS-CLASSIFIED ITEM WAS UNFIXABLE. A modded chestpiece whose name contains none of
    ///      the material keywords was Cloth - silent, permanent, and with no surface anywhere in
    ///      the game or the config for a user to say otherwise. The keyword lists are a
    ///      heuristic; a heuristic without an override is a bug generator.
    ///   2. A RULE CHANGE BETWEEN VERSIONS LEFT NO RECORD. Nothing on disk said which ruleset
    ///      produced a verdict, so nothing could notice that a verdict was stale. Everyone's
    ///      gear quietly re-sorted itself on the launch after an update and the only symptom was
    ///      that the game felt different.
    ///
    /// The Fatty pattern (libs-Tools\IMPLEMENTATIONS\Fatty.md, "JSON Food-Data Store + Version
    /// Migration System") fixes both with the same eight steps: put the derived data in a
    /// hand-editable file, stamp it with the version of the rules that produced it, back it up
    /// and re-derive when that version falls behind, and let the user mark individual entries as
    /// hand-authored so their fix outlives every rebuild. Config\ConfigMigration.cs is the other
    /// half of the same idea applied to the TOML file; this file and that one deliberately use
    /// the same vocabulary - version constant with an inline changelog, backup before mutating,
    /// warn naming the backup path, and stamp the new version only once the work has actually
    /// finished.
    ///
    /// WHAT LIVES WHERE. This file OWNS the data and the lookups and knows nothing about
    /// Valheim's item rules. <see cref="ArmorClassifier"/> owns the derivation and is the only
    /// thing that writes verdicts in. <see cref="ArmorUtils"/> is the read side the stealth
    /// formulas call. No Harmony patch anywhere in the three - the trigger lives in the patch
    /// package, which calls <see cref="ArmorClassifier.ScanIfNeeded"/>.
    /// </summary>
    public static class ArmorDataStore
    {
        /// <summary>
        /// The classification ruleset version this build writes. This doc comment is the
        /// migration changelog: every bump gets a line saying what changed and why the stored
        /// verdicts could not simply be carried forward.
        ///
        ///   1 = the v1.x classification (1.0.0 through 1.9.x). Material, weight and camo were
        ///       decided by raw <c>string.Contains</c> over the lowercased localisation token,
        ///       and the result was held in a private Dictionary that never reached disk. No
        ///       1.x build ever wrote a file, so strictly there are no version-1 files in the
        ///       wild - but "1" is still what <see cref="ReadFile"/> reports for a bare JSON
        ///       array, which is what any pre-versioning dump (a hand-written file, a
        ///       third-party tool, an early prerelease) looks like. Treating that shape as
        ///       version 1 and migrating it is strictly better than the alternative, which is
        ///       JsonUtility throwing on a top-level array it cannot read.
        ///
        ///   2 = v2.0. Two changes, one of which invalidates every stored verdict:
        ///       (a) The matcher tokenizes names into whole words and matches by word-set
        ///           overlap instead of substring containment. The thresholds and the keyword
        ///           lists are IDENTICAL to v1's - what changed is which items match, never what
        ///           a match means, so the balance is untouched. v1 matched "wolf" inside any
        ///           name that merely contained those four letters, "hide" inside "Hidden",
        ///           "root" inside any word with that fragment in it. Every such verdict is
        ///           wrong, and NOTHING IN A STORED RECORD SAYS WHICH ONES THEY ARE: the record
        ///           carries the answer, not the reasoning, so a correct "wolf" match on
        ///           ArmorWolfChest is indistinguishable from an accidental one. There is no
        ///           in-place repair available; the only thing that can tell them apart is
        ///           re-deriving from the item, which is what the migration forces.
        ///       (b) The matched camo keyword is now recorded (ArmorProfile.CamoKeyword), so the
        ///           camo system stops re-running its own substring pass. A v1-shaped record has
        ///           no such field at all, so it cannot be back-filled from what is stored.
        ///
        ///   3 = v2.0. THE ITEM SET CHANGED, not the verdicts. Until now the pass catalogued
        ///       anything ItemDrop.IsEquipable() accepted, which is a whitelist of ItemTypes and
        ///       therefore includes every monster attack in the game - a fuling's club and an
        ///       abomination's swing really are OneHandedWeapon ItemDrops that the creature
        ///       equips. A real world produced 1182 entries, mostly Abomination_attack1,
        ///       troll_log_swing_h and blob_attack_aoe, plus 69 name-collision warnings between
        ///       pairs of monster attacks. The classifier now also requires the item to carry an
        ///       icon, which is vanilla's own test for "a player can hold this"
        ///       (Humanoid.Pickup L13380 refuses an iconless pickup for players).
        ///
        ///       This bump exists because a narrower SET cannot be applied by re-deriving: the
        ///       stale records are for items the new pass never visits, so nothing would overwrite
        ///       them and they would be written back out forever. The migration therefore DROPS
        ///       records as well as verdicts - see <see cref="Migrate"/> - which is the only
        ///       version step so far that removes an entry rather than re-deriving it. Protected
        ///       entries survive, as they survive everything.
        ///
        ///       No stealth number moves. An item without an icon can never be picked up, so it
        ///       can never be equipped, so ArmorUtils could never have been asked about it.
        ///
        ///   4 = v2.0.1. THE MATCHER CHANGED, so every derived verdict is suspect and every one
        ///       of them is re-derived. Three changes, in descending order of how wrong the old
        ///       answer was:
        ///
        ///       (a) FUSED COMPOUNDS NOW MATCH at a word boundary. Whole-word matching missed
        ///           "blackmetal", and vanilla is inconsistent about the capital M - so
        ///           AxeBlackMetal was Metal while SwordBlackmetal, AtgeirBlackmetal,
        ///           BattleaxeBlackmetal and ShieldBlackmetal were CLOTH, the quietest material
        ///           in the table. Four of the game's seven black-metal items scored as cloth.
        ///           See ArmorClassifier.MatchFirst for the rule and its bounds.
        ///       (b) "silver" and "steel" joined the metal list, "fur" and "pelt" the leather
        ///           list. Silver is the notable one: v1 never listed it either, so every silver
        ///           item in every 1.x and 2.0.0 install has been scored as cloth since the mod
        ///           was written.
        ///       (c) Because (a) also applies to the localisation token, an item whose
        ///           m_dropPrefab is null - common on modded gear - can now be classified from
        ///           "$item_chestbronze" instead of falling through to Cloth.
        ///
        ///       This one DOES move stealth numbers, and upward for the affected items: a silver
        ///       sword goes from 0.1 to 0.5 armour-noise. That is the correction, not a side
        ///       effect. The eligible SET is unchanged, so unlike version 3 nothing is dropped -
        ///       ClearDerived plus a forced re-derivation is the whole migration. Protected
        ///       entries survive, as they survive everything.
        /// </summary>
        public const int CurrentDataVersion = 4;

        private const string FileName = "SoM_ArmorData.json";

        // Resolved lazily rather than in a static field initialiser. A throwing initialiser
        // produces a TypeInitializationException that poisons the whole type for the lifetime of
        // the process, and every later call site fails with a wrapped exception that names this
        // class instead of the thing that actually went wrong.
        private static string _filePath;

        /// <summary>Full path to SoM_ArmorData.json in the BepInEx config folder.</summary>
        public static string FilePath => _filePath ??= Path.Combine(BepInEx.Paths.ConfigPath, FileName);

        /// <summary>Where the file is copied before anything destructive happens to it.</summary>
        public static string BackupPath => FilePath + ".bak";

        // =====================================================================
        // THE DATA
        // =====================================================================

        /// <summary>
        /// Every record, in file order. This is the raw entry list: a migration keeps it and
        /// throws away only what was DERIVED from it.
        /// </summary>
        public static List<ArmorRecord> AllArmorData { get; private set; } = new List<ArmorRecord>();

        // ---- indices ---------------------------------------------------------------------
        // Ordinal comparers throughout. These keys are prefab names and localisation tokens -
        // machine identifiers, never user-facing text - so culture-sensitive comparison would be
        // both slower and wrong (the Turkish-I problem is a real way to lose "IronChest").

        // prefab name -> record. The classifier's upsert key. Fatty used List.Find here, which
        // is O(n) per item over a several-hundred-entry list; a dictionary costs one allocation
        // at load and removes the quadratic scan pass entirely.
        private static readonly Dictionary<string, ArmorRecord> _recordByPrefab =
            new Dictionary<string, ArmorRecord>(StringComparer.Ordinal);

        // THE HOT-PATH REVERSE INDEX. Keyed by exactly the string GetProfile is called with -
        // m_shared.m_name - because this is read once per equipped item per observing creature
        // per evaluation. Anything that requires massaging the key first (lowercasing, prefab
        // resolution, string concatenation) would allocate at 20 Hz per creature.
        //
        // Maintained in lockstep with the record list inside Index(), which is the single setter.
        // Any path that empties the records MUST go through ClearDerived()/ClearAll(), or
        // GetProfile keeps answering from an index that no longer describes anything.
        private static readonly Dictionary<string, ArmorProfile> _profileByItemName =
            new Dictionary<string, ArmorProfile>(StringComparer.Ordinal);

        // Localisation token -> prefab name. Item-derived, so it survives a rule change: the
        // pairing comes from the item itself and no classification rule can invalidate it.
        // Doubles as the collision detector in Index().
        private static readonly Dictionary<string, string> _prefabByItemName =
            new Dictionary<string, string>(StringComparer.Ordinal);

        // Prefabs the user has marked Protected. Hand-authored, so it outranks the heuristic and
        // survives BOTH a version migration and a RebuildArmorData rebuild - see IsProtected.
        private static readonly HashSet<string> _protected = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// Set when the stored verdicts must all be thrown away and re-derived - by a version
        /// migration or by a user rebuild. <see cref="ArmorClassifier"/> reads it to force a full
        /// pass instead of its normal "only classify what has no record" shortcut, and clears it
        /// only after that pass has completed AND been saved.
        /// </summary>
        public static bool NeedsReclassify { get; internal set; }

        /// <summary>True once <see cref="Init"/> has run, whether or not a file was found.</summary>
        public static bool Initialised { get; private set; }

        /// <summary>Number of catalogued items.</summary>
        public static int Count => AllArmorData.Count;

        // =====================================================================
        // LIFECYCLE
        // =====================================================================

        /// <summary>
        /// Loads the file if there is one and honours a pending RebuildArmorData request. Call
        /// once from plugin Awake, AFTER <see cref="SOMConfig.Init"/> - the rebuild switch has to
        /// exist before it can be read.
        ///
        /// The rebuild check lives here rather than in the caller (Fatty puts it in Plugin.Awake)
        /// so that there is exactly one call site that cannot be forgotten. A one-shot repair
        /// switch that only works when a second, unrelated line is also present is a repair
        /// switch that will eventually stop working.
        /// </summary>
        public static void Init()
        {
            if (Initialised) return;
            Initialised = true;

            if (File.Exists(FilePath))
            {
                Load();
            }
            else
            {
                // Not a warning. A fresh install has no file by definition, and the classifier's
                // first pass writes one; saying anything alarming here teaches users to ignore
                // the log, which is where the messages that matter also live.
                ClearAll();
                ShadowsOfMidgard.Log?.LogInfo(
                    $"[SoM] No armour data file yet. Every equipable item will be classified on this launch and " +
                    $"written to '{FilePath}'.");
            }

            // The user-facing one-shot. Null-guarded because Init() may be called before the
            // config has been bound in a test harness, and a missing switch means "no rebuild
            // requested", never a throw.
            if (SOMConfig.RebuildArmorData != null && SOMConfig.RebuildArmorData.Value)
                RequestRebuild();
        }

        /// <summary>
        /// Reads the file, rebuilds the indices, and starts a migration if the file is behind.
        ///
        /// ORDER IS THE POINT (Fatty recipe step 4). Clear everything, read, rebuild only the
        /// lookups that are derived from the ITEM - those survive a rule change because no rule
        /// produced them - then, if the file is stale, migrate and RETURN EARLY without touching
        /// the verdict index. Repopulating verdicts and then dropping them would work too, and
        /// would also make it very easy for a later edit to leave half of them behind.
        /// </summary>
        public static void Load()
        {
            try
            {
                ClearAll();

                // Nothing to load is not a failure, and it must not reach the catch below - that
                // reports a corrupt file and tells the user to go looking for a stray comma in a
                // file that does not exist.
                if (!File.Exists(FilePath)) return;

                string json = File.ReadAllText(FilePath);
                int fileVersion = ReadFile(json);

                // Item-derived and hand-authored lookups. Rebuilt either way: a migration throws
                // away the classification, not the catalogue, and emphatically not the user's
                // Protected flags - those are the fix a migration exists to preserve.
                for (int i = 0; i < AllArmorData.Count; i++)
                {
                    ArmorRecord rec = AllArmorData[i];
                    if (rec == null || string.IsNullOrEmpty(rec.PrefabName)) continue;

                    _recordByPrefab[rec.PrefabName] = rec;
                    if (rec.Protected) _protected.Add(rec.PrefabName);
                    if (!string.IsNullOrEmpty(rec.ItemName) && !_prefabByItemName.ContainsKey(rec.ItemName))
                        _prefabByItemName[rec.ItemName] = rec.PrefabName;
                }

                if (fileVersion < CurrentDataVersion)
                {
                    Migrate(fileVersion);
                    return;
                }

                if (fileVersion > CurrentDataVersion)
                {
                    // A downgrade. The verdicts in front of us were produced by rules this build
                    // does not have, so they are kept exactly as they are - re-deriving them with
                    // older rules would be a silent downgrade of the user's data. Worth saying out
                    // loud, because the next save stamps this build's lower version onto the file
                    // and re-upgrading will then correctly migrate it back.
                    ShadowsOfMidgard.Log?.LogWarning(
                        $"[SoM] '{FilePath}' was written by a newer build (data version {fileVersion}; this " +
                        $"build understands {CurrentDataVersion}). Its classifications are being used as-is. " +
                        "If you meant to downgrade, delete that file to have it rebuilt.");
                }

                // Current file: the stored verdicts are the ones this build would derive, so
                // index them and the classifier has nothing to do beyond items it has never seen.
                for (int i = 0; i < AllArmorData.Count; i++)
                    Index(AllArmorData[i]);

                ShadowsOfMidgard.Log?.LogInfo(
                    $"[SoM] Loaded armour data v{fileVersion}: {AllArmorData.Count} item(s), " +
                    $"{_protected.Count} hand-authored.");
            }
            catch (Exception ex)
            {
                // A file we cannot read is worse than no file, because it will keep failing every
                // launch. Preserve it (it may be hand-edited and repairable) and rebuild from
                // scratch over the top. NeedsReclassify forces the save even if the rebuilt data
                // happens to be identical, so the unreadable text is definitely replaced.
                ShadowsOfMidgard.Log?.LogError(
                    $"[SoM] Could not read '{FilePath}' ({ex.Message}). It is being backed up and rebuilt from " +
                    "scratch this launch; any hand edits in it are lost. If you edited it, check the backup for " +
                    "a stray comma or quote.");

                TryBackup("before rebuilding an unreadable file");
                ClearAll();
                NeedsReclassify = true;
            }
        }

        /// <summary>
        /// Reads either on-disk shape and returns the file's data version, populating
        /// <see cref="AllArmorData"/> either way.
        ///
        /// THE SNIFF IS NOT OPTIONAL. JsonUtility cannot deserialize a top-level array under any
        /// circumstances - <c>FromJson&lt;List&lt;T&gt;&gt;</c> throws, and there is no option to
        /// make it work. So a bare-array file has to be recognised by its first character and
        /// hand-wrapped into the object shape the serializer understands. Cheap: one TrimStart
        /// and one character compare, once per launch.
        /// </summary>
        private static int ReadFile(string json)
        {
            // ArmorJson handles both on-disk shapes - the versioned wrapper and the
            // pre-versioning bare array - and reports 1 for anything written before versioning
            // existed. See ArmorJson's file header for why this is not a JsonUtility call any
            // more: a v3 write of 663 records reached disk as a 24-byte stub with the whole
            // Armors field missing, and a serializer that can do that silently on the way out
            // does it silently on the way back in too.
            List<ArmorRecord> records;
            int version = ArmorJson.Read(json, CurrentDataVersion, out records);

            AllArmorData = records ?? new List<ArmorRecord>();
            return version;
        }

        /// <summary>
        /// Handles a file written by an older ruleset: back up, warn, drop the derived verdicts,
        /// keep everything else, and hand the work to the classifier.
        ///
        /// IT DELIBERATELY DOES NOT REWRITE THE JSON. The file on disk keeps saying the OLD
        /// version until <see cref="ArmorClassifier"/> has re-derived every entry and
        /// <see cref="Save"/> has succeeded. That is what makes a crash halfway through harmless:
        /// the next launch sees a stale version, migrates again, and gets it right. Stamping the
        /// new version here instead would leave a file that claims to be current while holding
        /// half old and half new verdicts - a state nothing can detect and nothing can repair.
        /// </summary>
        private static void Migrate(int fromVersion)
        {
            TryBackup($"before migrating from data version {fromVersion}");

            ShadowsOfMidgard.Log?.LogWarning(
                $"[SoM] Migrating armour data from version {fromVersion} to {CurrentDataVersion}. Every entry " +
                $"will be re-derived from the item, so ANY HAND EDITS IN '{FilePath}' WILL BE OVERWRITTEN " +
                $"unless the entry has \"Protected\": true. Your previous file has been copied to " +
                $"'{BackupPath}'. Why: the classification rules changed and a stored verdict does not record " +
                "which rule produced it, so a stale one cannot be told apart from a correct one.");

            // Only the derived verdicts go. The records, the prefab/token pairing and the
            // Protected set are all still valid - they describe the item, or the user, not the
            // ruleset.
            ClearDerived();

            // ...EXCEPT when the eligible SET narrowed, which is what version 3 did. A narrower
            // set cannot be applied by re-deriving: the classifier simply never visits the newly
            // excluded items, so nothing overwrites their records and Save() writes them straight
            // back out. They have to be removed here or they are immortal.
            if (fromVersion < 3) DropUnprotectedRecords();

            NeedsReclassify = true;
        }

        /// <summary>
        /// Removes every record the user has not marked Protected, leaving the classifier to
        /// rebuild the catalogue from whatever the current rules consider eligible.
        ///
        /// ONLY FOR A MIGRATION THAT NARROWED THE ELIGIBLE SET. A rule change that alters
        /// verdicts is handled by <see cref="ClearDerived"/> plus a forced re-derivation, which is
        /// cheaper and keeps the catalogue's shape; this throws the shape away too, and is
        /// therefore the more destructive of the two. Reach for it only when an entry can no
        /// longer be re-derived because the pass will not visit its item at all.
        ///
        /// PROTECTED ENTRIES SURVIVE, exactly as they survive a rebuild and a verdict migration.
        /// A hand-authored answer is the user overruling the heuristic, and a heuristic that has
        /// just been told it was over-broad is in no position to overrule them back. The cost is
        /// that a Protected record for a monster attack stays in the file; the alternative is
        /// silently discarding the one kind of entry the whole Protected mechanism exists to keep.
        /// </summary>
        private static void DropUnprotectedRecords()
        {
            int before = AllArmorData.Count;

            // Rebuilt rather than removed in place: RemoveAll on the list would still leave the
            // three indices holding the dropped prefabs, and re-indexing from a filtered list is
            // both shorter and impossible to get half-right.
            var kept = new List<ArmorRecord>(_protected.Count);

            for (int i = 0; i < AllArmorData.Count; i++)
            {
                ArmorRecord rec = AllArmorData[i];
                if (rec == null || string.IsNullOrEmpty(rec.PrefabName)) continue;
                if (rec.Protected) kept.Add(rec);
            }

            AllArmorData = kept;

            _recordByPrefab.Clear();
            _prefabByItemName.Clear();
            ClearDerived();

            for (int i = 0; i < kept.Count; i++)
            {
                ArmorRecord rec = kept[i];
                _recordByPrefab[rec.PrefabName] = rec;
                if (!string.IsNullOrEmpty(rec.ItemName) && !_prefabByItemName.ContainsKey(rec.ItemName))
                    _prefabByItemName[rec.ItemName] = rec.PrefabName;
            }

            ShadowsOfMidgard.Log?.LogInfo(
                $"[SoM] Dropped {before - kept.Count} catalogue entry(ies) for items a player cannot hold; " +
                $"kept {kept.Count} hand-authored. The catalogue is being rebuilt from the narrower set.");
        }

        /// <summary>
        /// The user-facing one-shot rebuild: the same backup + clear + flag path as a migration,
        /// but driven by SOMConfig.RebuildArmorData rather than by a version bump. For when the
        /// classifier gets something wrong and there is no version change to hang a migration off
        /// - most often right after installing an armour mod.
        ///
        /// PROTECTED ENTRIES SURVIVE THIS TOO, and that is a deliberate difference from "rebuild
        /// everything". If a rebuild wiped hand-authored verdicts, a user with one item fixed by
        /// hand could never rebuild the rest without losing that fix, which would make the two
        /// features mutually exclusive - and the fix is the more valuable of the two.
        /// </summary>
        public static void RequestRebuild()
        {
            TryBackup("before rebuilding on request");

            ShadowsOfMidgard.Log?.LogWarning(
                $"[SoM] 'RebuildArmorData' is on: every armour entry is being re-derived from scratch this " +
                $"launch and any hand edits in '{FilePath}' will be overwritten, EXCEPT entries you marked " +
                $"\"Protected\": true - those are kept. Your previous file has been copied to '{BackupPath}'. " +
                "The setting turns itself back off once the rebuild completes.");

            ClearDerived();
            NeedsReclassify = true;
        }

        /// <summary>
        /// Writes the wrapper, stamped with <see cref="CurrentDataVersion"/>. Returns true only
        /// if the bytes actually reached disk.
        ///
        /// THE RETURN VALUE IS LOAD-BEARING (Fatty recipe step 7). The version stamp only exists
        /// on disk after this succeeds, so <see cref="NeedsReclassify"/> may only be cleared on a
        /// true. Fatty's equivalent swallows the exception and returns void, which means a failed
        /// write is indistinguishable from a successful one and the flag gets cleared anyway -
        /// the migration then never re-runs even though it never landed.
        /// </summary>
        public static bool Save()
        {
            try
            {
                // Pretty-printed, because the entire purpose of this file is that a human opens
                // it and edits one line.
                int written;
                string text = ArmorJson.Write(CurrentDataVersion, AllArmorData, out written);

                // -----------------------------------------------------------------------------
                // COMPOSE-TIME CHECK. The serializer cannot lose the catalogue silently again.
                // -----------------------------------------------------------------------------
                // This is the assertion the old JsonUtility path did not have and could not have
                // had: it reported success off the in-memory list length, so a write that
                // produced a 24-byte stub still logged "663 item(s)" and the store had no idea.
                // ArmorJson.Write returns what it ACTUALLY emitted, so a mismatch is caught here,
                // before the bytes reach disk, and the file is left alone rather than replaced
                // with something worse than what is already there.
                //
                // The two counts differ legitimately only for records with no PrefabName, which
                // Write skips - those cannot be looked up or repaired and are not worth keeping.
                int skipped = AllArmorData.Count - written;

                if (written == 0 && AllArmorData.Count > 0)
                {
                    ShadowsOfMidgard.Log?.LogError(
                        $"[SoM] Refusing to write '{FilePath}': the store holds {AllArmorData.Count} " +
                        "record(s) but serialising them produced none, so writing would replace a good " +
                        "file with an empty one. Classification is correct for this session and nothing " +
                        "was persisted. Please report this - it should be impossible.");
                    return false;
                }

                File.WriteAllText(FilePath, text);

                // -----------------------------------------------------------------------------
                // READ-BACK VERIFY. Once per save, on a load path, against a file we just wrote.
                // -----------------------------------------------------------------------------
                // Cheap insurance against everything downstream of the serializer - a truncating
                // antivirus, a full disk that File.WriteAllText did not complain about, a
                // synchronised folder that swapped the file underneath us. If what is on disk
                // does not read back as what we composed, the flag stays up and next launch
                // rebuilds rather than trusting a file nobody has verified.
                if (!VerifyOnDisk(written, out string why))
                {
                    ShadowsOfMidgard.Log?.LogError(
                        $"[SoM] Wrote '{FilePath}' but reading it straight back {why}. Classification is " +
                        "correct for this session; the file is not trustworthy and will be rebuilt next " +
                        "launch. If a sync client or antivirus watches your config folder, that is the " +
                        "first thing to check.");
                    return false;
                }

                ShadowsOfMidgard.Log?.LogInfo(
                    $"[SoM] Wrote armour data v{CurrentDataVersion}: {written} item(s), verified on disk -> " +
                    $"'{FilePath}'." +
                    (skipped > 0 ? $" {skipped} record(s) with no prefab name were dropped." : string.Empty));

                return true;
            }
            catch (Exception ex)
            {
                ShadowsOfMidgard.Log?.LogError(
                    $"[SoM] Could not write '{FilePath}' ({ex.Message}). Classification is correct for this " +
                    "session but nothing was persisted, so the same work happens again next launch.");
                return false;
            }
        }

        /// <summary>
        /// Reads the file back and confirms it holds <paramref name="expected"/> records at the
        /// current version. Returns false with a human-readable reason on any disagreement.
        /// </summary>
        private static bool VerifyOnDisk(int expected, out string why)
        {
            try
            {
                string back = File.ReadAllText(FilePath);

                List<ArmorRecord> records;
                int version = ArmorJson.Read(back, CurrentDataVersion, out records);

                int count = records?.Count ?? 0;

                if (count != expected)
                {
                    why = $"found {count} record(s) where {expected} were written";
                    return false;
                }

                if (version != CurrentDataVersion)
                {
                    why = $"reported data version {version} where {CurrentDataVersion} was written";
                    return false;
                }

                why = null;
                return true;
            }
            catch (Exception ex)
            {
                why = $"failed: {ex.Message}";
                return false;
            }
        }

        // =====================================================================
        // READ SIDE - the hot path
        // =====================================================================

        /// <summary>
        /// The verdict for an equipped item, or null if it is not in the catalogue.
        ///
        /// Called once per equipped item per observing creature per evaluation, so it is a plain
        /// dictionary hit on a string the caller already has in hand: no lowercasing, no prefab
        /// resolution, no allocation. See <see cref="ArmorRecord.ItemName"/> for why the
        /// localisation token is the key rather than the prefab name.
        ///
        /// NULL MEANS "NO OPINION", NOT "NOTHING". Callers must treat a miss the way
        /// <see cref="ArmorUtils"/> does - as a zero contribution, which is the direction that
        /// produces LESS perception (cross-cutting rule 8).
        /// </summary>
        public static ArmorProfile GetProfile(string itemName)
        {
            if (string.IsNullOrEmpty(itemName)) return null;

            if (_profileByItemName.TryGetValue(itemName, out ArmorProfile profile))
                return profile;

            NoteMiss(itemName);
            return null;
        }

        /// <summary>Convenience overload for the call sites that hold an ItemData. Null-safe throughout.</summary>
        public static ArmorProfile GetProfile(ItemDrop.ItemData item)
        {
            if (item == null || item.m_shared == null) return null;
            return GetProfile(item.m_shared.m_name);
        }

        /// <summary>The record for a prefab, or null. Not a hot path - this is the classifier's key.</summary>
        public static ArmorRecord GetRecord(string prefabName)
        {
            if (string.IsNullOrEmpty(prefabName)) return null;
            return _recordByPrefab.TryGetValue(prefabName, out ArmorRecord record) ? record : null;
        }

        /// <summary>
        /// Recovers a prefab name from a localisation token, for callers that hold an ItemData
        /// whose m_dropPrefab is null (which is common for modded items). Mirrors Fatty's
        /// GetPrefabNameForInGameName.
        /// </summary>
        public static string GetPrefabNameForItemName(string itemName)
        {
            if (string.IsNullOrEmpty(itemName)) return null;
            return _prefabByItemName.TryGetValue(itemName, out string prefab) ? prefab : null;
        }

        /// <summary>
        /// Whether this prefab's verdict is hand-authored and must not be re-derived. True for
        /// anything with "Protected": true in the file - through a migration, through a rebuild,
        /// through everything.
        /// </summary>
        public static bool IsProtected(string prefabName)
        {
            return !string.IsNullOrEmpty(prefabName) && _protected.Contains(prefabName);
        }

        // =====================================================================
        // WRITE SIDE - the single setter
        // =====================================================================

        /// <summary>
        /// Files one item's verdict, creating the record if it is new. Returns true when
        /// something that gets written to disk actually changed, so the caller can decide whether
        /// a save is warranted.
        ///
        /// THIS IS THE ONLY SETTER, and it is the only place the reverse index is touched, which
        /// is what keeps the index and the records from drifting. The profile handed in is COPIED
        /// into the record and the index entry is then rebuilt FROM THE RECORD - never aliased to
        /// the caller's instance. The classifier is free to hand in a scratch object it reuses,
        /// and a caller holding a returned profile cannot be surprised by it changing under them
        /// (cross-cutting rule 10, applied inside the mod as well as at its edges).
        /// </summary>
        public static bool Upsert(string prefabName, string itemName, float baseArmor, ArmorProfile profile)
        {
            if (string.IsNullOrEmpty(prefabName) || profile == null) return false;

            bool changed = false;

            ArmorRecord record = GetRecord(prefabName);
            if (record == null)
            {
                record = new ArmorRecord { PrefabName = prefabName };
                AllArmorData.Add(record);
                _recordByPrefab[prefabName] = record;
                changed = true;
            }

            string weight = profile.Weight.ToString();
            string material = profile.Material.ToString();
            string camoKeyword = profile.CamoKeyword ?? string.Empty;

            if (!string.Equals(record.ItemName, itemName, StringComparison.Ordinal))
            {
                // The token this item is looked up by has changed - a mod update renaming a
                // localisation key is the realistic cause. Drop the old key from both indices
                // BEFORE overwriting it, or the hot path keeps answering with this item's
                // previous verdict for a name that no longer belongs to it. Only remove entries
                // this prefab actually owns, so a collision loser cannot evict the winner.
                if (!string.IsNullOrEmpty(record.ItemName)
                    && _prefabByItemName.TryGetValue(record.ItemName, out string previousOwner)
                    && string.Equals(previousOwner, prefabName, StringComparison.Ordinal))
                {
                    _prefabByItemName.Remove(record.ItemName);
                    _profileByItemName.Remove(record.ItemName);
                }

                record.ItemName = itemName;
                changed = true;
            }

            // Exact float comparison on purpose: this number is copied straight out of the
            // prefab, so it is either bit-identical to what is stored or the item genuinely
            // changed (a mod update, a rebalance) and the file should say so.
            if (record.BaseArmor != baseArmor) { record.BaseArmor = baseArmor; changed = true; }

            if (!string.Equals(record.Weight, weight, StringComparison.Ordinal)) { record.Weight = weight; changed = true; }
            if (!string.Equals(record.Material, material, StringComparison.Ordinal)) { record.Material = material; changed = true; }
            if (record.Camo != profile.HasCamoTag) { record.Camo = profile.HasCamoTag; changed = true; }
            if (!string.Equals(record.CamoKeyword, camoKeyword, StringComparison.Ordinal)) { record.CamoKeyword = camoKeyword; changed = true; }

            Index(record);
            return changed;
        }

        /// <summary>
        /// Refreshes only the facts that come from the ITEM - the lookup token and the base
        /// armour - and re-indexes the record's STORED verdict without re-deriving it. Returns
        /// true when something that gets written to disk changed.
        ///
        /// This is the protected-entry path, and it is why it exists as a separate method rather
        /// than as a flag on <see cref="Upsert"/>: after a migration or a rebuild the verdict
        /// index has been emptied, so a hand-authored record has no live profile to hand back to
        /// the classifier and nothing for the classifier to pass in. Rebuilding the profile from
        /// the record here keeps the string-to-enum conversion in one place and keeps the
        /// classifier from having to know that stored verdicts are strings at all.
        /// </summary>
        public static bool Refresh(string prefabName, string itemName, float baseArmor)
        {
            ArmorRecord record = GetRecord(prefabName);
            if (record == null) return false;

            bool changed = false;

            if (!string.Equals(record.ItemName, itemName, StringComparison.Ordinal))
            {
                if (!string.IsNullOrEmpty(record.ItemName)
                    && _prefabByItemName.TryGetValue(record.ItemName, out string previousOwner)
                    && string.Equals(previousOwner, prefabName, StringComparison.Ordinal))
                {
                    _prefabByItemName.Remove(record.ItemName);
                    _profileByItemName.Remove(record.ItemName);
                }

                record.ItemName = itemName;
                changed = true;
            }

            if (record.BaseArmor != baseArmor) { record.BaseArmor = baseArmor; changed = true; }

            Index(record);
            return changed;
        }

        /// <summary>
        /// Marks a prefab's stored verdict as hand-authored, or releases it. The in-file
        /// equivalent is editing "Protected"; this exists so a console command or a settings UI
        /// can do the same thing without asking the user to edit JSON.
        ///
        /// Returns false if there is no such record - protecting an entry that does not exist
        /// would silently do nothing on the next rebuild, which is the sort of no-op that gets
        /// reported as a bug.
        /// </summary>
        public static bool SetProtected(string prefabName, bool isProtected)
        {
            ArmorRecord record = GetRecord(prefabName);
            if (record == null) return false;

            record.Protected = isProtected;
            if (isProtected) _protected.Add(prefabName);
            else _protected.Remove(prefabName);

            return true;
        }

        // Rebuilds one record's entry in the verdict index. Called from Upsert (new/changed
        // entry) and from Load (whole file at once), so there is exactly one conversion from
        // stored strings to runtime enums.
        private static void Index(ArmorRecord record)
        {
            if (record == null || string.IsNullOrEmpty(record.PrefabName)) return;
            if (string.IsNullOrEmpty(record.ItemName)) return;

            // Two prefabs sharing one localisation token - a mod cloning a vanilla item and
            // keeping its name is the usual cause. The index can only hold one verdict for the
            // key the hot path uses, so first-in wins and the collision is reported rather than
            // silently resolved: which of the two is "right" is a judgement only the user can
            // make, and the fix is to give one of them its own name or mark it Protected.
            if (_prefabByItemName.TryGetValue(record.ItemName, out string owner)
                && !string.Equals(owner, record.PrefabName, StringComparison.Ordinal))
            {
                WarnCollisionOnce(record.ItemName, owner, record.PrefabName);
                return;
            }

            _prefabByItemName[record.ItemName] = record.PrefabName;
            _profileByItemName[record.ItemName] = ToProfile(record);
        }

        // Stored strings -> runtime enums. Unparseable text falls back to Light/Cloth: those are
        // the least-perceived values of each enum (0.1 penalty, 0.1 noise - see ArmorUtils), so a
        // typo in a hand-edited file can only ever make SoM perceive LESS than it should, which
        // is the direction cross-cutting rule 8 requires.
        private static ArmorProfile ToProfile(ArmorRecord record)
        {
            ArmorProfile profile = new ArmorProfile();

            // An empty field is left at the constructor default rather than warned about: that is
            // what a record written by an older, shorter shape looks like, and it is exactly the
            // case a migration is about to overwrite anyway.
            if (!string.IsNullOrEmpty(record.Weight))
            {
                if (Enum.TryParse(record.Weight, true, out ArmorWeight weight)) profile.Weight = weight;
                else WarnBadFieldOnce(record.PrefabName, "Weight", record.Weight, "Light");
            }

            if (!string.IsNullOrEmpty(record.Material))
            {
                if (Enum.TryParse(record.Material, true, out ArmorMaterial material)) profile.Material = material;
                else WarnBadFieldOnce(record.PrefabName, "Material", record.Material, "Cloth");
            }

            profile.HasCamoTag = record.Camo;
            profile.CamoKeyword = record.CamoKeyword ?? string.Empty;
            return profile;
        }

        // =====================================================================
        // HOUSEKEEPING
        // =====================================================================

        // Drops ONLY what the classification rules produced. Everything else - the records, the
        // prefab/token pairing, the Protected set - describes the item or the user and outlives
        // any rule change.
        private static void ClearDerived()
        {
            _profileByItemName.Clear();
        }

        // Drops everything, including the records. Only for "we have no usable file".
        private static void ClearAll()
        {
            AllArmorData.Clear();
            _recordByPrefab.Clear();
            _prefabByItemName.Clear();
            _protected.Clear();
            ClearDerived();
            NeedsReclassify = false;
        }

        private static void TryBackup(string why)
        {
            try
            {
                if (File.Exists(FilePath))
                    File.Copy(FilePath, BackupPath, overwrite: true);
            }
            catch (Exception ex)
            {
                // Not fatal. The records are already in memory and the re-derivation is
                // deterministic, so the worst case is that the user loses hand edits they could
                // otherwise have recovered - which is worth one loud line, not an abort.
                ShadowsOfMidgard.Log?.LogError(
                    $"[SoM] Could not copy '{FilePath}' to '{BackupPath}' {why} ({ex.Message}). Continuing " +
                    "anyway; if you had hand-edited that file, its contents are about to be replaced.");
            }
        }

        // =====================================================================
        // ONE-TIME DIAGNOSTICS
        // =====================================================================
        // Every one of these fires from a path that repeats - per item, per evaluation, per
        // launch - so each is deduplicated and then capped. An unbounded warning on a 20 Hz path
        // is how a log ends up with 65k lines and no usable information in it.

        private static readonly HashSet<string> _missReported = new HashSet<string>(StringComparer.Ordinal);
        private const int MaxMissesReported = 8;

        private static void NoteMiss(string itemName)
        {
            // The set is bounded by the number of distinct item names in the game, so it cannot
            // grow without limit; the cap is on the LOG, not on the deduplication.
            if (!_missReported.Add(itemName)) return;
            if (_missReported.Count > MaxMissesReported) return;

            ShadowsOfMidgard.Log?.LogInfo(
                $"[SoM] No armour data for equipped item '{itemName}'; it contributes nothing to visibility or " +
                "noise this session. Expected only if a mod added the item after the catalogue was built - turn " +
                "on RebuildArmorData to pick it up." +
                (_missReported.Count == MaxMissesReported ? " (further items of this kind will not be reported)" : string.Empty));
        }

        private static readonly HashSet<string> _collisionReported = new HashSet<string>(StringComparer.Ordinal);

        private static void WarnCollisionOnce(string itemName, string owner, string loser)
        {
            if (!_collisionReported.Add(itemName)) return;

            ShadowsOfMidgard.Log?.LogWarning(
                $"[SoM] Two items share the name '{itemName}': '{owner}' and '{loser}'. SoM looks armour up by " +
                $"that name, so '{owner}' wins and '{loser}' is treated as uncatalogued. Give one of them a " +
                "distinct name if the two should score differently.");
        }

        private static readonly HashSet<string> _badFieldReported = new HashSet<string>(StringComparer.Ordinal);

        private static void WarnBadFieldOnce(string prefabName, string field, string value, string fallback)
        {
            if (!_badFieldReported.Add(prefabName + "/" + field)) return;

            ShadowsOfMidgard.Log?.LogWarning(
                $"[SoM] '{prefabName}' has {field} = \"{value}\" in {FileName}, which is not a valid value. " +
                $"Using {fallback} instead. Valid {field} values: " +
                string.Join(", ", Enum.GetNames(field == "Weight" ? typeof(ArmorWeight) : typeof(ArmorMaterial))) + ".");
        }
    }
}
