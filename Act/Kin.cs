using System;
using System.Collections.Generic;
using UnityEngine;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // "ITS OWN KIND" - WHO A CALL FOR HELP IS ADDRESSED TO (2.1.1)
    // =====================================================================================
    //
    // THE REPORT THIS ANSWERS. 2.1.0 made ally calls work for the first time, and the first player
    // report was that a Neck called boars, bears and greydwarfs. It did: the only test was vanilla's
    // BaseAI.IsEnemy (Decompiled_1.0.32 BaseAI.cs:1193-1290), which answers "would these two fight",
    // and every Meadows and Black Forest creature is Faction.ForestMonsters (:1226, same faction ->
    // not enemies). "Would not fight it" is not "is one of its pack". IsEnemy stays as the first
    // gate - nothing hostile to the caller ever answers - and this file adds the second question.
    //
    // THE RULE (owner, 2026-12-08): a creature calls its own FAMILY. A Neck calls Necks; a Greydwarf
    // calls Greydwarfs, Brutes and Shamans; a Fuling calls its shamans and berserkers. Any other
    // species in earshot is a BYSTANDER and only comes on the noise roll in AllyCall.
    //
    // HOW A FAMILY IS TOLD, in order, first hit wins:
    //   1. Vanilla's own pack: the same non-empty Character.m_group (the string IsEnemy itself
    //      reads first, BaseAI.cs:1203-1207).
    //   2. The same non-empty Character.m_name (the display-name token, "$enemy_neck"): two prefabs
    //      of one creature, such as a mod's biome variants.
    //   3. The same family word, read from the prefab name by <see cref="FamilyOf"/>.
    //
    // WHY THE PREFAB NAME AND NOT A TABLE. A table of vanilla creatures is right on the day it is
    // written and wrong for every creature mod and every game update after it. Vanilla's naming is
    // regular enough to read instead - checked against every prefab in
    // libs-Tools\1.0\ASSET-DATA\spawns-1.0.32\spawn_data_1.0.32.json (tools\kin-check). When the
    // reading is wrong for some modded name, the creature is a bystander rather than family, which
    // is the direction that calls FEWER creatures.
    //
    // THREADING. Main thread only. ALLOCATION. One string per prefab type, once, then none.
    // =====================================================================================

    /// <summary>Decides whether two creatures are the same family for a call for help.</summary>
    public static class Kin
    {
        // Family word by prefab hash. Prefab hashes are stable for the process, so this never needs
        // pruning: it is bounded by the number of creature prefab TYPES, not creatures.
        private static readonly Dictionary<int, string> _familyByPrefab = new Dictionary<int, string>();

        /// <summary>
        /// Whether <paramref name="b"/> is one of <paramref name="a"/>'s own kind. Symmetric. False for
        /// a null on either side; true for the same creature.
        /// </summary>
        public static bool SameFamily(Character a, Character b)
        {
            if (a == null || b == null) return false;
            if (ReferenceEquals(a, b)) return true;

            string group = a.m_group;
            if (!string.IsNullOrEmpty(group) && string.Equals(group, b.m_group, StringComparison.Ordinal)) return true;

            string name = a.m_name;
            if (!string.IsNullOrEmpty(name) && string.Equals(name, b.m_name, StringComparison.Ordinal)) return true;

            string fa = FamilyOf(a);
            if (fa.Length == 0) return false;
            return string.Equals(fa, FamilyOf(b), StringComparison.Ordinal);
        }

        /// <summary>The family word of a live creature, cached per prefab. Empty when it cannot be read.</summary>
        public static string FamilyOf(Character c)
        {
            if (c == null) return string.Empty;

            ZNetView nview = c.m_nview;
            ZDO zdo = nview != null && nview.IsValid() ? nview.GetZDO() : null;
            // No ZDO (a creature mid-teardown): read the instance name, uncached. FamilyOf(string)
            // drops the "(Clone)" Unity appends.
            if (zdo == null) return FamilyOf(c.gameObject.name);

            int prefab = zdo.GetPrefab();
            if (_familyByPrefab.TryGetValue(prefab, out string family)) return family;

            GameObject go = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefab) : null;
            family = FamilyOf(go != null ? go.name : c.gameObject.name);
            _familyByPrefab[prefab] = family;
            return family;
        }

        /// <summary>
        /// The family word in a prefab name, lower case. PURE (no Unity, no game state), so
        /// tools\kin-check runs it against the real prefab list without a game.
        ///
        ///   Greydwarf, Greydwarf_Elite, Greydwarf_Shaman_Frozen -> "greydwarf"   (the part before '_')
        ///   Goblin, GoblinBrute, GoblinShaman                   -> "goblin"      (the first CamelCase word)
        ///   Skeleton_Poison, Charred_Melee, Draugr_Elite        -> "skeleton", "charred", "draugr"
        ///   Neck, Boar, Bjorn, Troll                            -> themselves
        ///   Greyling                                            -> "greydwarf"   (the one vanilla exception)
        ///
        /// A leading part that reads as a mod's tag rather than a creature - all capitals or digits
        /// ("RRR_", "TW_"), or shorter than three letters - is skipped, so a creature pack whose
        /// prefabs all start with the same tag is not one big family.
        /// </summary>
        public static string FamilyOf(string prefabName)
        {
            if (string.IsNullOrEmpty(prefabName)) return string.Empty;

            int clone = prefabName.IndexOf('(');
            if (clone > 0) prefabName = prefabName.Substring(0, clone);
            prefabName = prefabName.Trim();
            if (prefabName.Length == 0) return string.Empty;

            // The first '_' part that looks like a creature word.
            string part = null;
            int start = 0;
            while (start <= prefabName.Length)
            {
                int end = prefabName.IndexOf('_', start);
                if (end < 0) end = prefabName.Length;
                if (end > start)
                {
                    string candidate = prefabName.Substring(start, end - start);
                    if (!LooksLikeTag(candidate)) { part = candidate; break; }
                }
                start = end + 1;
            }
            if (part == null) part = prefabName;   // nothing but tags: the whole name is the family

            // Its first CamelCase word: stop at a capital that follows a lower-case letter, or at a digit.
            int cut = part.Length;
            for (int i = 1; i < part.Length; i++)
            {
                char ch = part[i];
                if (char.IsDigit(ch) || (char.IsUpper(ch) && char.IsLower(part[i - 1]))) { cut = i; break; }
            }
            string word = cut >= 3 ? part.Substring(0, cut) : part;   // "gdKing" stays whole, not "gd"

            word = word.ToLowerInvariant();
            return word == "greyling" ? "greydwarf" : word;
        }

        private static bool LooksLikeTag(string part)
        {
            if (part.Length < 3) return true;
            for (int i = 0; i < part.Length; i++)
                if (char.IsLower(part[i])) return false;
            return true;
        }

        /// <summary>Forgets the per-prefab cache. World unload and plugin teardown.</summary>
        public static void Clear() => _familyByPrefab.Clear();
    }
}
