using System;
using System.Collections.Generic;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // THE SHAPES
    // =====================================================================================
    // Three layers, deliberately separate:
    //
    //   ArmorProfile   - the RUNTIME verdict. What the visibility, noise and camo formulas
    //                    read. Lives only in memory, one instance per catalogued item, handed
    //                    out by ArmorDataStore.GetProfile on the hot path.
    //   ArmorRecord    - the ON-DISK twin of that verdict, plus the item facts it was derived
    //                    from and the user's Protected flag. Hand-editable.
    //
    // There used to be a third, ArmorDataFile, a [Serializable] wrapper holding a DataVersion
    // and a List<ArmorRecord> for JsonUtility to serialize. It is gone: ArmorJson composes and
    // parses the wrapper directly, so the shape lives in one file instead of being split between
    // a DTO here and a serializer call there. ArmorJson's header has the whole story - a v3 save
    // of 663 records reached a tester's disk as a 24-byte stub with the Armors field absent.
    //
    // Why the split at all: the runtime verdict wants enums (fast, exhaustive switch), the file
    // wants strings (a user editing SoM_ArmorData.json must not have to know that Metal is 2).
    // ArmorDataStore is the only thing that converts between them, in one place each way.
    //
    // See ArmorDataStore.cs for why this data lives in a file rather than in v1's in-memory
    // Dictionary.
    // =====================================================================================

    /// <summary>
    /// How heavy a piece of gear is, derived from <c>m_shared.m_armor</c>. Drives the
    /// visibility penalty in <see cref="ArmorUtils.GetTotalStealthPenalty"/>.
    ///
    /// FROZEN, for the same reason as the enums in Api/StealthTypes.cs: this is v1 public
    /// surface. Both the names and the ordinal order are load-bearing - the names because they
    /// are what gets written into SoM_ArmorData.json and parsed back out of it (so a rename
    /// would silently invalidate every user's file), the order because a sibling comparing
    /// weights with &gt;= would change meaning. Additions go on the end only.
    /// </summary>
    public enum ArmorWeight
    {
        Light,
        Medium,
        Heavy
    }

    /// <summary>
    /// What a piece of gear is made of, derived from its name. Drives the noise contribution in
    /// <see cref="ArmorUtils.GetTotalArmorNoise"/>. Frozen for the same reasons as
    /// <see cref="ArmorWeight"/>.
    ///
    /// The classifier only ever produces Cloth, Leather or Metal - v1's rules did the same and
    /// the port keeps them exactly. Bone, Bark, Magic and Unknown exist because v1 declared them
    /// and because they are now genuinely reachable: a user may type any of them into
    /// SoM_ArmorData.json by hand, and <see cref="ArmorUtils.GetTotalArmorNoise"/>'s default
    /// branch (0.2) is what answers for them. That branch was dead code in v1.
    /// </summary>
    public enum ArmorMaterial
    {
        Cloth,
        Leather,
        Metal,
        Bone,
        Bark,
        Magic,
        Unknown
    }

    /// <summary>
    /// One item's stealth verdict, as the hot path reads it.
    ///
    /// A class rather than a struct on purpose: every consumer ported from v1 does
    /// <c>if (profile == null) continue;</c>, and a store miss has to be expressible. See
    /// <see cref="ArmorUtils"/> for why a miss contributes nothing rather than something.
    ///
    /// TREAT INSTANCES HANDED OUT BY THE STORE AS READ-ONLY. They are the store's own cache
    /// entries, not copies, because copying one per equipped item per observing creature per
    /// evaluation is exactly the kind of steady-state allocation v2 exists to remove. The fields
    /// are writable because the store builds them field-by-field; nothing downstream writes.
    /// </summary>
    public class ArmorProfile
    {
        /// <summary>Defaults to the LIGHTEST verdict, which is the one that produces the least perception (cross-cutting rule 8).</summary>
        public ArmorWeight Weight = ArmorWeight.Light;

        /// <summary>Defaults to the QUIETEST verdict, for the same reason as <see cref="Weight"/>.</summary>
        public ArmorMaterial Material = ArmorMaterial.Cloth;

        /// <summary>True when the item's name carries one of the camouflage keywords.</summary>
        public bool HasCamoTag = false;

        /// <summary>
        /// WHICH camouflage keyword matched ("wolf", "swamp", "ghillie", ...), or empty.
        ///
        /// New in v2 and additive. v1's camo system re-ran its own <c>name.Contains(keyword)</c>
        /// pass over the raw item name to work out which biome a camo piece belonged to, which
        /// meant the substring bug this classifier fixes existed in two places and only one of
        /// them was ever going to get fixed. The matched word is known at classification time, so
        /// it is recorded here once instead of being recomputed per item per evaluation.
        /// </summary>
        public string CamoKeyword = "";
    }

    /// <summary>
    /// One item's entry in SoM_ArmorData.json.
    ///
    /// PLAIN PUBLIC FIELDS, AND THEY STAY THAT WAY. <see cref="ArmorJson"/> reads and writes
    /// this shape by hand now, so the old JsonUtility constraint no longer enforces itself - but
    /// the constraint was good discipline and the field list is the file format. Adding a member
    /// here does nothing until ArmorJson is taught to read and write it, and renaming one
    /// invalidates every user's file. Treat both as version bumps.
    ///
    /// The enums are stored as their NAMES rather than their ordinals, because the entire point
    /// of putting this on disk is that a user can open it and fix a mis-classified item.
    /// "Material": "Metal" is editable; "Material": 2 is a puzzle.
    ///
    /// [Serializable] is kept although nothing needs it today: it costs one metadata flag and it
    /// is what any future tooling that wants to round-trip a record through a real serializer
    /// will look for.
    /// </summary>
    [Serializable]
    public class ArmorRecord
    {
        /// <summary>
        /// The prefab name ("ArmorBronzeChest"). The record's identity, and the string the
        /// classifier tokenizes - it is PascalCase, so it splits into real words, which the
        /// localisation token below does not.
        /// </summary>
        public string PrefabName;

        /// <summary>
        /// <c>m_shared.m_name</c>, the localisation token ("$item_chestbronze").
        ///
        /// This is the key the HOT PATH looks up, which is why it is stored rather than
        /// recomputed: an <c>ItemDrop.ItemData</c> in a player's inventory carries m_shared
        /// directly, so reading this costs a field access, whereas recovering the prefab name
        /// would mean touching <c>m_dropPrefab.name</c> - and UnityEngine.Object.name marshals a
        /// fresh string out of native code on every single access.
        /// </summary>
        public string ItemName;

        /// <summary>
        /// <c>m_shared.m_armor</c> at quality 1, the number the weight thresholds were applied
        /// to. Stored so a user can see why an item was called Heavy without having to look it
        /// up. Deliberately NOT the upgraded value: the store is per prefab, and keying off a
        /// per-instance quality would make the same chestpiece classify differently on two
        /// players.
        /// </summary>
        public float BaseArmor;

        /// <summary>Name of an <see cref="ArmorWeight"/> value. Unparseable text falls back to Light.</summary>
        public string Weight;

        /// <summary>Name of an <see cref="ArmorMaterial"/> value. Unparseable text falls back to Cloth.</summary>
        public string Material;

        /// <summary>Whether the item counts as camouflage.</summary>
        public bool Camo;

        /// <summary>The camo keyword that matched, or empty. See <see cref="ArmorProfile.CamoKeyword"/>.</summary>
        public string CamoKeyword;

        /// <summary>
        /// THE USER'S PERMANENT FIX. Set this to true by hand and the classifier stops
        /// re-deriving this entry: Weight, Material, Camo and CamoKeyword are then whatever the
        /// file says, and they survive a data-version migration AND a RebuildArmorData rebuild.
        ///
        /// This is the whole reason the data is on disk. v1 rebuilt its classification from
        /// scratch on every launch out of a private Dictionary, so a modded chestpiece the
        /// keyword rules called Cloth was Cloth forever and there was nothing a user could do
        /// about it. Mirrors Fatty's _hardcoded / IsHardcoded set, with one deliberate
        /// difference: Fatty protects only the diet and always re-derives the drink flag,
        /// whereas here the protected verdict is the whole verdict, because SoM's three fields
        /// are one judgement about one item rather than two independent axes.
        /// </summary>
        public bool Protected;
    }

    // THE ON-DISK WRAPPER - a DataVersion stamp and an Armors array - is composed and parsed by
    // ArmorJson rather than by a DTO class. It is still a WRAPPER AND NOT A BARE ARRAY, and that
    // is still the entire trick: the version number is what lets a future build know that the
    // entries in front of it were produced by rules it no longer agrees with. Without it a rule
    // change silently re-sorts everyone's gear, because nothing ever notices the file is stale.
    //
    // ArmorJson still reads the pre-versioning bare-array shape and reports it as version 1, so
    // an early hand-written file migrates instead of being rejected.
}
