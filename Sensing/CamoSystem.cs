using System;
using System.Collections.Generic;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Camouflage: how well a player's surroundings and gear blend together, 0..1.
    ///
    /// v1 <c>Systems/CamoSystem.cs:52</c>, ported term for term:
    ///
    ///     camo = Clamp01(biome + armor)
    ///       biome = cfg.BiomeCamo         in Meadows/BlackForest/Swamp/Plains/Mistlands
    ///             = cfg.BiomeCamo * 0.5   in Mountain
    ///             = 0                     everywhere else, including None
    ///       armor = camoCount &gt; 0 ? cfg.ArmorCamo * Min(1, camoCount / 4) : 0
    ///
    /// where <c>camoCount</c> is the number of EQUIPPED items whose camouflage keyword maps to the
    /// biome the player is standing in. Defaults put the ceiling at 0.15 + 0.10 = 0.25.
    ///
    /// Consumed through <see cref="PlayerProfile.EffectiveVisibility"/> - v1's
    /// <c>SensingEvaluator.cs:15</c>, <c>Visibility * (1 - Hiding) * (1 - Camo)</c>.
    ///
    /// =====================================================================================
    /// THE ONE REAL CHANGE: THE KEYWORD IS READ, NOT RE-DERIVED
    /// =====================================================================================
    /// v1 asked the armour classifier whether an item was camouflage, threw away WHICH keyword
    /// had matched, and then re-ran its own <c>itemName.ToLowerInvariant().Contains(keyword)</c>
    /// pass over the raw localisation token to find out again (v1 <c>:95-105</c>). Two
    /// consequences, and the second is the one that matters:
    ///
    ///   - Cost: one string allocation plus up to ten substring searches per equipped item, per
    ///     observing creature, per evaluation (survey §9D).
    ///   - Correctness: the substring bug the v2 armour package exists to remove lived in TWO
    ///     places, and fixing the classifier alone would have left this copy of it running. v1's
    ///     "wolf" matched inside any token containing those four letters, in whatever unrelated
    ///     item a mod happened to ship.
    ///
    /// <see cref="ArmorProfile.CamoKeyword"/> now carries the word the classifier actually matched
    /// on properly tokenized names, so this file looks it up instead of guessing again. The
    /// keyword strings are exactly v1's list, so <see cref="ArmorBiomeMap"/>'s keys still line up
    /// 1:1 with them.
    ///
    /// A NULL PROFILE CONTRIBUTES NOTHING. <see cref="ArmorDataStore"/> returns null for an
    /// uncatalogued item, and cross-cutting rule 8 makes that a zero rather than a guess: camo is
    /// additive toward concealment, so the smallest contribution is the one that perceives most,
    /// and zero is precisely vanilla - vanilla has no camouflage mechanic at all.
    ///
    /// =====================================================================================
    /// KNOWN-DEAD ROWS, KEPT ON PURPOSE
    /// =====================================================================================
    /// Survey §4 measured which of these keywords appear in real Valheim localisation tokens.
    /// <c>troll</c>, <c>root</c>, <c>fenring</c>, <c>wolf</c> and <c>lox</c> do; <c>forest</c>,
    /// <c>snow</c>, <c>plains</c> and <c>mist</c> almost certainly match no vanilla armour token
    /// at all, so the Mistlands and Plains rows are effectively dead in an unmodded game. And
    /// <c>camo</c>/<c>ghillie</c> are tagged by the classifier but have NO row here, so a ghillie
    /// suit sets the camo flag and then matches no biome, contributing zero forever.
    ///
    /// All of that is v1's behaviour exactly, and it is preserved rather than repaired: the rows
    /// are live the moment a mod ships a "snow" or "ghillie" armour, and adding a ghillie row
    /// would be a balance change to an unmeasured system in the same release that moved
    /// everything else. Plan WP-4: known quirks stay, documented, fixed one at a time in 2.1.
    /// </summary>
    public static class CamoSystem
    {
        // =============================================================================
        // BIOME TABLES
        // =============================================================================
        // v1 held these as HashSet<Heightmap.Biome>. They are masks here instead, because
        // Heightmap.Biome's members are powers of two (None=0, Meadows=1, Swamp=2, Mountain=4,
        // BlackForest=8, Plains=0x10, AshLands=0x20, DeepNorth=0x40, Ocean=0x100,
        // Mistlands=0x200, All=0x37F - decompile L110054) and vanilla itself tests membership by
        // masking them (L95572, L98378, L110481). A mask test is one AND instruction against a
        // compile-time constant; a HashSet lookup is a hash, a bucket walk and an equality
        // comparison through EqualityComparer<Biome>.Default, which on this Unity's Mono boxes.
        //
        // Heightmap.Biome is NOT declared [Flags] - the attribute at L110069 belongs to BiomeArea -
        // but C# permits bitwise operators on any enum, and every value FindBiome can return is a
        // single member, so the mask test answers identically to v1's Contains for every input
        // that can actually occur.

        // v1 :9-16. Full cfg.BiomeCamo.
        private const Heightmap.Biome CamoFriendlyBiomes =
            Heightmap.Biome.Meadows | Heightmap.Biome.BlackForest | Heightmap.Biome.Swamp |
            Heightmap.Biome.Plains | Heightmap.Biome.Mistlands;

        // v1 :19-22. Half. Open ground with cover in patches.
        private const Heightmap.Biome PartialCamoBiomes = Heightmap.Biome.Mountain;

        /// <summary>
        /// One camouflage keyword and the biomes it blends into. v1's <c>ArmorBiomeMap</c>
        /// (<c>:25-41</c>) with its ten rows, its pairings and its declaration order intact.
        /// </summary>
        private struct CamoBiomeRule
        {
            public readonly string Keyword;
            public readonly Heightmap.Biome Biomes;

            public CamoBiomeRule(string keyword, Heightmap.Biome biomes)
            {
                Keyword = keyword;
                Biomes = biomes;
            }
        }

        // An array rather than a Dictionary, matching ArmorClassifier's reasoning for its own
        // keyword tables: at ten entries a linear scan of short strings beats hashing one, the
        // order is fixed so the same item always resolves the same way, and - unlike v1's
        // Dictionary walk - iterating it allocates no enumerator.
        private static readonly CamoBiomeRule[] ArmorBiomeMap =
        {
            new CamoBiomeRule("forest",  Heightmap.Biome.BlackForest | Heightmap.Biome.Meadows),
            new CamoBiomeRule("troll",   Heightmap.Biome.BlackForest | Heightmap.Biome.Meadows),

            new CamoBiomeRule("swamp",   Heightmap.Biome.Swamp),
            new CamoBiomeRule("root",    Heightmap.Biome.Swamp),

            new CamoBiomeRule("snow",    Heightmap.Biome.Mountain | Heightmap.Biome.DeepNorth),
            new CamoBiomeRule("fenring", Heightmap.Biome.Mountain | Heightmap.Biome.DeepNorth),
            new CamoBiomeRule("wolf",    Heightmap.Biome.Mountain | Heightmap.Biome.DeepNorth),

            new CamoBiomeRule("plains",  Heightmap.Biome.Plains),
            new CamoBiomeRule("lox",     Heightmap.Biome.Plains),

            new CamoBiomeRule("mist",    Heightmap.Biome.Mistlands),
        };

        // v1 :114. A full four-piece set is the whole bonus; anything less is pro rata.
        private const float FullCamoSetPieces = 4f;

        // =============================================================================
        // EVALUATION
        // =============================================================================

        /// <summary>
        /// Computes this player's camouflage factor and publishes it, with its two terms, onto the
        /// profile. Returns the factor for a caller that wants it immediately.
        ///
        /// Once per player per tick, never per observing creature: every input is player-intrinsic
        /// (survey §0). v1 paid for this per (creature, player) pair, and it was the most expensive
        /// of the four systems - two <c>Heightmap.FindHeightmap</c> linear scans, an allocating
        /// <c>GetEquippedItems()</c> walk, one <c>ToLowerInvariant()</c> per equipped item and up
        /// to ten substring searches on each (survey §9B, §9C, §9D).
        /// </summary>
        public static float Evaluate(PlayerProfile profile, float now)
        {
            if (profile == null) return 0f;

            StealthConfigModel cfg = SOMConfig.Active;

            if (!cfg.EnableCamoSystem)
            {
                // Cleared rather than left alone, for the same reason as HidingSystem's disabled
                // branch: v1 recomputed on every read so the toggle took effect at once, and a
                // cached 0.25 would otherwise keep concealing the player after it was switched off.
                profile.SetCamo(0f, 0f, 0f);
                return 0f;
            }

            // Through the sampler's staleness gate rather than off profile.Biome directly. A biome
            // reading older than the sampler's trust window describes where the player WAS, and
            // walking out of the swamp must take the swamp bonus with it. The gate answers
            // Biome.None when it has no current reading, which scores zero on both terms below -
            // the same as standing in the Ocean, and the same as vanilla, which has no notion of
            // biome camouflage.
            Heightmap.Biome biome = VegetationSampler.CurrentBiome(profile, now);

            float biomeTerm = BiomeTerm(biome, cfg);
            float armorTerm = ArmorTerm(profile.Player, biome, cfg);

            float camo = Mathf.Clamp01(biomeTerm + armorTerm);

            profile.SetCamo(camo, biomeTerm, armorTerm);
            return camo;
        }

        /// <summary>
        /// The biomes a camouflage keyword blends into, as a mask, or <c>Biome.None</c> for a
        /// keyword with no row - which includes <c>camo</c> and <c>ghillie</c>, both of which the
        /// classifier tags and neither of which v1 ever mapped to a biome. Null and unknown
        /// keywords answer None as well.
        ///
        /// Public because it is the readable form of v1's <c>ArmorBiomeMap</c>: a console command
        /// or a diagnostic that wants to explain why a piece of gear is not helping needs to ask
        /// this question, and re-deriving the table somewhere else is exactly the duplication this
        /// package removed.
        /// </summary>
        public static Heightmap.Biome BiomesFor(string camoKeyword)
        {
            if (string.IsNullOrEmpty(camoKeyword)) return Heightmap.Biome.None;

            for (int i = 0; i < ArmorBiomeMap.Length; i++)
            {
                // OrdinalIgnoreCase, not the ordinal equality a switch would compile to. The
                // classifier only ever writes these words in lower case, but SoM_ArmorData.json is
                // hand-editable by design (see ArmorRecord.Protected), and a user who types "Wolf"
                // should not silently lose the mapping. Ten comparisons of six-character strings,
                // only for items that are actually tagged as camouflage.
                if (string.Equals(ArmorBiomeMap[i].Keyword, camoKeyword, StringComparison.OrdinalIgnoreCase))
                    return ArmorBiomeMap[i].Biomes;
            }

            return Heightmap.Biome.None;
        }

        /// <summary>
        /// True when this item's camouflage keyword blends into <paramref name="biome"/>. A null
        /// profile, an untagged item and an unmapped keyword all answer false.
        /// </summary>
        public static bool MatchesBiome(ArmorProfile profile, Heightmap.Biome biome)
        {
            if (profile == null || !profile.HasCamoTag) return false;
            if (biome == Heightmap.Biome.None) return false;

            return (BiomesFor(profile.CamoKeyword) & biome) != 0;
        }

        // =============================================================================
        // TERMS
        // =============================================================================

        // v1 :68-80.
        private static float BiomeTerm(Heightmap.Biome biome, StealthConfigModel cfg)
        {
            if ((CamoFriendlyBiomes & biome) != 0) return cfg.BiomeCamo;
            if ((PartialCamoBiomes & biome) != 0) return cfg.BiomeCamo * 0.5f;

            // Ocean, AshLands, DeepNorth and None. Note that DeepNorth is a valid TARGET for the
            // snow/fenring/wolf armour rows but is not itself a camo-friendly biome, which is v1's
            // table exactly: the armour helps there, the terrain does not.
            return 0f;
        }

        // v1 :82-117.
        private static float ArmorTerm(Player player, Heightmap.Biome biome, StealthConfigModel cfg)
        {
            // No loaded body means no readable inventory. Not a degradation to apologise for: the
            // armour term is worth at most cfg.ArmorCamo (0.10 by default) and zero is the
            // rule-8-safe direction, whereas guessing would hand concealment to a player SoM
            // cannot see the gear of.
            if (player == null) return 0f;

            // Nothing can match None, so the whole inventory walk is skippable. v1 did the walk
            // anyway and then failed every comparison inside it.
            if (biome == Heightmap.Biome.None) return 0f;

            Inventory inventory = player.GetInventory();
            if (inventory == null) return 0f;

            // GetAllItems + an m_equipped filter, exactly as ArmorUtils does, rather than v1's
            // GetEquippedItems(). Vanilla's GetEquippedItems allocates a fresh List and applies
            // the identical filter (decompile L57488), so this walks the same items with no
            // garbage. The SET is unchanged from v1 - weapons, shields, torches and capes all
            // count, which is what the balance assumes.
            List<ItemDrop.ItemData> items = inventory.GetAllItems();
            if (items == null) return 0f;

            int camoCount = 0;
            for (int i = 0; i < items.Count; i++)
            {
                ItemDrop.ItemData item = items[i];
                if (item == null || !item.m_equipped) continue;

                // Null for an uncatalogued item, which contributes nothing. See the class remarks.
                ArmorProfile profile = ArmorUtils.GetArmorProfile(item);
                if (!MatchesBiome(profile, biome)) continue;

                camoCount++;
            }

            if (camoCount <= 0) return 0f;

            return cfg.ArmorCamo * Mathf.Min(1f, camoCount / FullCamoSetPieces);
        }
    }
}
