using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Derives every equipable item's stealth verdict from the ObjectDB and files it in
    /// <see cref="ArmorDataStore"/>. SoM's analogue of Fatty's FoodScanner: the writer side of
    /// the data store, and the only thing in the mod that decides what a piece of gear IS.
    ///
    /// NO HARMONY PATCH LIVES HERE, deliberately. The patch package owns the triggers and calls
    /// <see cref="ScanIfNeeded"/> from them - Fatty's pair is a ZNetScene.Awake postfix (early,
    /// works on vanilla-only setups where the ObjectDB is already filled) plus a
    /// Player.OnSpawned postfix (late, and the one that actually catches Jotunn-injected modded
    /// items). This method is safe to call from both and from anywhere else: it claims the run
    /// itself, and it reports "not ready" rather than half-scanning an empty database.
    ///
    /// THE RULES ARE v1's, EXACTLY. Material iron/bronze/metal vs leather/hide vs cloth; weight
    /// from m_armor at the 12 and 28 thresholds; the twelve camo keywords in the order v1 listed
    /// them. Not one number and not one word has moved, because these feed the visibility and
    /// noise formulas and changing them is a balance change.
    ///
    /// WHAT DID CHANGE IS THE MATCHER, and only in which items it matches, never in what a match
    /// means. v1 lowercased the item name and asked <c>string.Contains</c>, so a keyword hit
    /// anywhere inside any word: "hide" inside "Hidden", "root" inside a name that merely
    /// contained those four letters, "wolf" inside "Werewolf". This tokenizes the name into whole
    /// words and matches by set overlap, which is what Fatty does and for the same reason. The
    /// trade is real and worth naming: whole-word matching also MISSES fused compounds a
    /// substring scan would have caught (Fatty's "Meatbug" is the canonical example), so an
    /// armour mod that names a piece "Werewolfmail" now falls through to Cloth. That is what the
    /// store's "Protected": true flag is for - a permanent, per-item, user-authored answer, which
    /// v1 had no way to express at all.
    /// </summary>
    public static class ArmorClassifier
    {
        // =====================================================================
        // THE RULES - v1's, verbatim
        // =====================================================================

        // Arrays rather than HashSets, and in v1's declaration order. Three reasons: at two and
        // three entries a linear scan beats a hash lookup; the order fixes WHICH keyword is
        // reported when several match, so the same item always produces the same CamoKeyword and
        // the JSON file has no spurious diffs between launches; and the order is the priority
        // order, which is information a HashSet would throw away.
        // -------------------------------------------------------------------------------------
        // SILVER AND STEEL ARE NEW IN 2.0.1, AND SILVER IS A STRAIGHT BUG FIX.
        // -------------------------------------------------------------------------------------
        // v1's list was iron/bronze/metal, and it was wrong about vanilla for the whole 1.x line:
        // nothing matched "silver", so SwordSilver, MaceSilver, KnifeSilver, ShieldSilver and
        // every modded silver piece fell through to Cloth - the QUIETEST material in the table
        // (0.1 against metal's 0.5). Mountain-tier silver gear was five times quieter than the
        // bronze it replaced. "steel" is not a vanilla material at all and is here purely for
        // armour mods, which use it constantly.
        private static readonly string[] MetalWords = { "iron", "bronze", "metal", "silver", "steel" };

        // "fur" and "pelt" are new in 2.0.1 for the same reason: they are unambiguous hide words
        // that v1 simply did not list, so a fur piece scored as cloth.
        //
        // DELIBERATELY NOT ADDED: "bear", "scale", "chitin", "bone". Each is a plausible material
        // in some mod and a creature or shape name in another - "bear" alone reaches BearClaw and
        // Bearded - so guessing at them would trade one silent mis-classification for a different
        // one. They are exactly what "Protected": true in SoM_ArmorData.json is for, and as of
        // 2.0.1 that flag actually survives to disk (see ArmorJson).
        private static readonly string[] LeatherWords = { "leather", "hide", "fur", "pelt" };

        private static readonly string[] CamoWords =
        {
            "forest", "troll", "swamp", "root", "snow", "fenring",
            "wolf", "plains", "lox", "mist", "camo", "ghillie",
        };

        // v1: armor <= 12 Light, <= 28 Medium, else Heavy. Applied to m_shared.m_armor, the
        // quality-1 value, NOT to the upgraded per-instance number - see ArmorRecord.BaseArmor.
        private const float LightArmorMax = 12f;
        private const float MediumArmorMax = 28f;

        /// <summary>
        /// Splits PascalCase/camelCase into whole words: "ArmorBronzeChest" -> armor, bronze,
        /// chest. Identical to Fatty's splitter, because the problem is identical.
        /// </summary>
        private static readonly Regex WordSplitter =
            new Regex(@"[A-Z]?[a-z0-9]+|[A-Z0-9]+(?![a-z])", RegexOptions.Compiled);

        // Reused across the whole pass instead of allocated per item. Safe because this is
        // main-thread only and nothing between Clear() and the last read can re-enter Derive:
        // the derivation calls nothing but the splitter and the store. It is never handed out
        // (cross-cutting rule 10) - the profile that leaves this class is always a fresh object.
        private static readonly HashSet<string> _words = new HashSet<string>(StringComparer.Ordinal);

        // =====================================================================
        // PASS STATE
        // =====================================================================

        private static bool _hasScanned;
        private static int _passes;
        private static bool _deferralLogged;

        // A bounded number of attempts per session. The pass is idempotent and cheap, so letting
        // a second trigger retry after a failed SAVE is useful - a config folder locked by the
        // user's text editor for a second is a real and self-healing failure. Letting it retry
        // forever, if some future trigger ends up on a per-frame hook, is not.
        private const int MaxPassesPerSession = 3;

        /// <summary>True once a full pass has completed; diagnostics and tests.</summary>
        public static bool HasScanned => _hasScanned;

        // =====================================================================
        // ENTRY POINTS
        // =====================================================================

        /// <summary>
        /// Classifies every equipable item in the ObjectDB, if that has not already happened (or
        /// if a migration or rebuild has asked for it again), and persists the result.
        ///
        /// Returns true when a pass ran to completion. FALSE MEANS "NOT YET, ASK AGAIN": the
        /// usual cause is that the ObjectDB is not populated, which is normal at ZNetScene.Awake
        /// on a modded setup and is exactly why a second, later trigger exists. It never throws.
        ///
        /// SYNCHRONOUS, where Fatty's is a coroutine batching 100 items a frame. The set here is
        /// only the items that can be equipped - a few hundred rather than the whole item
        /// database - and unlike food data, nothing can be evaluated correctly until it is
        /// finished: the first creature to look at a player mid-scan would read a half-built
        /// catalogue and score their armour as if they were not wearing any. Being synchronous
        /// also means the ObjectDB list cannot be mutated out from under the loop, so unlike
        /// Fatty this does not need to snapshot it first.
        /// </summary>
        public static bool ScanIfNeeded()
        {
            try
            {
                // NeedsReclassify in the guard, not just _hasScanned: a pass whose save failed
                // leaves the flag up, and the next trigger this session gets to try again.
                if (_hasScanned && !ArmorDataStore.NeedsReclassify) return false;
                if (_passes >= MaxPassesPerSession) return false;

                // Defensive and idempotent. The plugin is meant to have called this at Awake, but
                // a scan against an unloaded store would re-derive and overwrite a perfectly good
                // file, including every Protected entry in it. That is unrecoverable, so it is
                // worth one branch to make it impossible.
                ArmorDataStore.Init();

                ObjectDB db = ObjectDB.instance;
                if (db == null || db.m_items == null || db.m_items.Count == 0)
                {
                    // Not an error and not a lost feature: on a modded setup the item database is
                    // filled after ZNetScene.Awake, so the early trigger is expected to find
                    // nothing and the later one is expected to succeed. Said once, because this
                    // path costs nothing and a future trigger on a per-frame hook would otherwise
                    // print it sixty times a second.
                    if (!_deferralLogged)
                    {
                        _deferralLogged = true;
                        ShadowsOfMidgard.Log?.LogInfo(
                            "[SoM] Item database not populated yet; armour classification deferred to the next trigger.");
                    }

                    return false;
                }

                _passes++;
                _hasScanned = true;

                bool forced = ArmorDataStore.NeedsReclassify;
                List<GameObject> items = db.m_items;

                int catalogued = 0;
                int derived = 0;
                int failures = 0;
                bool changed = false;
                Exception firstFailure = null;

                for (int i = 0; i < items.Count; i++)
                {
                    // Per-item, so one malformed prefab from one mod cannot cost the other five
                    // hundred items their classification.
                    try
                    {
                        if (ProcessItem(items[i], forced, ref catalogued, ref derived)) changed = true;
                    }
                    catch (Exception ex)
                    {
                        failures++;
                        if (firstFailure == null) firstFailure = ex;
                    }
                }

                if (failures > 0)
                {
                    // One line for the whole pass, not one per item: a mod that breaks every one
                    // of its prefabs the same way would otherwise write hundreds of identical
                    // stack traces and bury everything else in the log.
                    ShadowsOfMidgard.Log?.LogError(
                        $"[SoM] {failures} item(s) could not be classified and will contribute nothing to " +
                        $"visibility or noise. First failure: {firstFailure}");
                }

                // UNCONDITIONAL SAVE AFTER A FORCED PASS, even when the re-derived data is
                // identical to what was already in memory (Fatty recipe step 6). The version
                // stamp only reaches disk through a save, so skipping it because "nothing
                // changed" leaves the file reporting the old version and the migration re-runs on
                // every single launch, forever.
                bool saved = false;
                if (changed || forced) saved = ArmorDataStore.Save();

                if (forced && saved)
                {
                    // Cleared only after a completed pass AND a confirmed write (recipe step 7),
                    // so a crash or a failed write anywhere above leaves the flag up and the whole
                    // migration retries cleanly next launch rather than leaving a half-migrated
                    // file that claims to be current.
                    ArmorDataStore.NeedsReclassify = false;

                    // The rebuild switch is a genuine one-shot: turn it back off now that the work
                    // is on disk, so the next launch is an ordinary one and hand edits made after
                    // this point survive. Only after a confirmed save - flipping it on a failed
                    // write would silently discard the user's request.
                    if (SOMConfig.RebuildArmorData != null && SOMConfig.RebuildArmorData.Value)
                        SOMConfig.RebuildArmorData.Value = false;
                }

                string outcome = changed || forced ? (saved ? "saved" : "NOT SAVED") : "no change";
                ShadowsOfMidgard.Log?.LogInfo(
                    $"[SoM] Armour classification complete: {catalogued} equipable item(s), {derived} derived " +
                    $"this pass ({outcome}){(forced ? ", full re-derivation" : string.Empty)}.");

                return true;
            }
            catch (Exception ex)
            {
                // The stealth systems still run; every item just scores as uncatalogued, which
                // under cross-cutting rule 8 means armour contributes nothing rather than
                // something wrong. Say what was lost in those terms.
                ShadowsOfMidgard.Log?.LogError(
                    $"[SoM] Feature lost - armour classification. Armour will not affect visibility or noise " +
                    $"this session. Reason: {ex}");
                return false;
            }
        }

        /// <summary>
        /// Derives a verdict for one item without consulting or touching the store. Returns a
        /// FRESH instance every call - never the store's cached profile and never a shared
        /// scratch (cross-cutting rule 10), so the caller may keep it, mutate it, or throw it
        /// away.
        ///
        /// This is the "what would the rules say about this item" question. The "what does SoM
        /// currently think about this item" question is <see cref="ArmorDataStore.GetProfile(ItemDrop.ItemData)"/>,
        /// and that is the one the hot path asks - it is a dictionary hit, where this is a regex
        /// and a dozen string comparisons. Never call this per frame.
        /// </summary>
        public static ArmorProfile Classify(ItemDrop.ItemData item)
        {
            if (item == null || item.m_shared == null) return new ArmorProfile();

            // The prefab name is the good token source (PascalCase splits into real words), so it
            // is worth recovering when the ItemData carries one. m_dropPrefab is null on plenty
            // of modded items, in which case the localisation token is all there is - and it is a
            // poor source, for the reason spelled out in Derive.
            string prefabName = null;
            if (item.m_dropPrefab != null) prefabName = item.m_dropPrefab.name;
            if (string.IsNullOrEmpty(prefabName))
                prefabName = ArmorDataStore.GetPrefabNameForItemName(item.m_shared.m_name);

            return Derive(prefabName, item.m_shared);
        }

        // =====================================================================
        // THE PASS
        // =====================================================================

        // Returns true when something that gets written to disk changed.
        private static bool ProcessItem(GameObject go, bool forced, ref int catalogued, ref int derived)
        {
            if (go == null) return false;

            ItemDrop drop = go.GetComponent<ItemDrop>();
            if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null) return false;

            // Only what can actually end up in GetEquippedItems, which is the only set the read
            // side can ever ask about. Vanilla's own IsEquipable is the definition rather than a
            // hand-kept list of ItemTypes, so a Valheim update that adds an equipment slot is
            // picked up for free. Cataloguing the other several hundred items would cost nothing
            // at runtime but would bury the ten lines a user actually wants to edit under a
            // thousand entries for arrows, ore and building materials.
            if (!drop.m_itemData.IsEquipable()) return false;

            // ---------------------------------------------------------------------------------
            // AND A PLAYER MUST BE ABLE TO HOLD IT. IsEquipable() ALONE IS NOT THAT TEST.
            // ---------------------------------------------------------------------------------
            // IsEquipable() (L58185) is a whitelist of ItemTypes - OneHandedWeapon, Chest, Bow and
            // so on. Monster attacks pass it, because that is genuinely what they are: a fuling's
            // club and an abomination's swing are ItemDrops of type OneHandedWeapon that the
            // creature equips. So the first pass catalogued 1182 "equipable" items, of which most
            // were things like Abomination_attack1, troll_log_swing_h, blob_attack_aoe and
            // GoblinShaman_attack_fireball, and 69 of the 69 name collisions it warned about were
            // between two monster attacks nobody can wear.
            //
            // THE ICON TEST IS VANILLA'S OWN, NOT A HEURISTIC. Humanoid.Pickup (L13380) opens with:
            //
            //     if (IsPlayer() && (m_shared.m_icons == null || m_shared.m_icons.Length == 0
            //                        || m_itemData.m_variant >= m_shared.m_icons.Length))
            //         return false;
            //
            // - the game refuses to let a PLAYER pick up an iconless item at all. So "has at least
            // one icon" is precisely "a player can hold this", stated by the game rather than
            // guessed at from a name pattern. The variant clause is per-instance and cannot apply
            // to an ObjectDB prefab, which is always variant 0, so only the emptiness half is
            // reproduced here.
            //
            // THIS CANNOT CHANGE BALANCE, and that is why it is safe to add to a shipped model.
            // ArmorUtils only ever asks about items returned by GetEquippedItems, an item can only
            // be equipped if it was picked up, and an iconless item can never be picked up by a
            // player. Everything this excludes was contributing exactly nothing already; what
            // changes is the size of the file the user is invited to hand-edit, and the number of
            // collision warnings between two prefabs neither of which they will ever wear.
            //
            // WEAPONS AND TOOLS STAY. They are not armour, but ArmorUtils scores every equipped
            // item by weight and an uncatalogued one contributes zero - so dropping them WOULD be
            // a balance change (a sword is Light, +0.1 visibility). Only the unholdable goes.
            ItemDrop.ItemData.SharedData sharedForIcon = drop.m_itemData.m_shared;
            if (sharedForIcon.m_icons == null || sharedForIcon.m_icons.Length == 0) return false;

            // The prefab's own name. On an ObjectDB entry this is the clean prefab name with no
            // "(Clone)" suffix, because nothing has instantiated it.
            string prefabName = go.name;
            if (string.IsNullOrEmpty(prefabName)) return false;

            ItemDrop.ItemData.SharedData shared = drop.m_itemData.m_shared;
            catalogued++;

            ArmorRecord record = ArmorDataStore.GetRecord(prefabName);

            // Derive when there is nothing stored, or when a migration/rebuild asked for a full
            // re-derivation. A hand-authored entry is exempt from the second case and only from
            // the second case: if it has no record at all there is nothing to protect.
            bool needsDerive = record == null || (forced && !ArmorDataStore.IsProtected(prefabName));

            if (!needsDerive)
            {
                // Keeps the stored verdict, refreshes the facts that come from the item (a mod
                // update can change m_armor or rename a localisation key) and re-indexes it,
                // which matters because a forced pass emptied the verdict index.
                return ArmorDataStore.Refresh(prefabName, shared.m_name, shared.m_armor);
            }

            ArmorProfile profile = Derive(prefabName, shared);
            derived++;

            if (SOMConfig.DebugVision != null && SOMConfig.DebugVision.Value)
            {
                ShadowsOfMidgard.Log?.LogInfo(
                    $"[SoM] Classified '{prefabName}': {profile.Weight}/{profile.Material}" +
                    (profile.HasCamoTag ? $" camo:{profile.CamoKeyword}" : string.Empty) +
                    $" (armor={shared.m_armor:F0})");
            }

            return ArmorDataStore.Upsert(prefabName, shared.m_name, shared.m_armor, profile);
        }

        // =====================================================================
        // THE DERIVATION
        // =====================================================================

        // Both name sources are fed in, and neither is localised. Localization.instance.Localize
        // would give beautifully splittable words ("Bronze Helmet"), and it is exactly the wrong
        // thing to use: it is language-dependent, so a German client would classify "Bronzehelm"
        // as Cloth while an English one called it Metal, and the same player would be quieter or
        // louder depending on their client language. Prefab names and localisation TOKENS are
        // machine identifiers and are identical on every machine.
        //
        // The token is nearly useless as a word source on its own, and that is worth knowing when
        // reading a verdict: Valheim's tokens are lowercase and fused ("$item_chestbronze"), so
        // splitting one yields "item" and "chestbronze" and no keyword matches. v1's substring
        // scan DID find "bronze" in there. The prefab name ("ArmorBronzeChest") is what replaces
        // that, which is why the store keys records by prefab and why Classify goes out of its
        // way to recover a prefab name before falling back to the token.
        private static ArmorProfile Derive(string prefabName, ItemDrop.ItemData.SharedData shared)
        {
            ArmorProfile profile = new ArmorProfile();
            if (shared == null) return profile;

            _words.Clear();
            AddWords(prefabName, _words);
            AddWords(shared.m_name, _words);

            // ---- MATERIAL. v1: iron/bronze/metal -> Metal, else leather/hide -> Leather, else
            // Cloth. The else is unconditional in v1 too - there is no "unknown material", and
            // Cloth is both the commonest correct answer and the quietest, which is the safe
            // direction to be wrong in (cross-cutting rule 8).
            if (MatchFirst(MetalWords) != null) profile.Material = ArmorMaterial.Metal;
            else if (MatchFirst(LeatherWords) != null) profile.Material = ArmorMaterial.Leather;
            else profile.Material = ArmorMaterial.Cloth;

            // ---- WEIGHT. Straight off the item's own armour rating, so it needs no keywords and
            // is the one part of this that a modded item can never get wrong.
            float armor = shared.m_armor;
            profile.Weight = armor <= LightArmorMax ? ArmorWeight.Light
                           : armor <= MediumArmorMax ? ArmorWeight.Medium
                           : ArmorWeight.Heavy;

            // ---- CAMO. v1 asked twelve Contains questions and kept only the yes/no; the matched
            // word is recorded now so the camo system can map the piece to its biome without
            // re-running the same broken substring scan.
            string camo = MatchFirst(CamoWords);
            profile.CamoKeyword = camo ?? string.Empty;
            profile.HasCamoTag = camo != null;

            return profile;
        }

        /// <summary>
        /// Shortest remainder a fused compound may leave and still count as a match. Three
        /// characters, chosen against the false positives whole-word matching was introduced to
        /// kill rather than picked for roundness:
        ///
        ///   "rooted"    vs "root"   -> remainder "ed"  (2) -> REJECTED, as v1's substring scan
        ///                                                     should have been
        ///   "blackmetal" vs "metal" -> remainder "black" (5) -> matched
        ///   "chestbronze" vs "bronze" -> remainder "chest" (5) -> matched
        ///   "hidden"    vs "hide"   -> not a prefix or a suffix at all -> never considered
        /// </summary>
        private const int MinCompoundRemainder = 3;

        // =====================================================================
        // MATCHING
        // =====================================================================
        //
        // WHOLE WORD FIRST, THEN FUSED COMPOUNDS. THE SECOND HALF IS NEW IN 2.0.1 AND IT FIXES A
        // REGRESSION AGAINST v1 ON VANILLA'S OWN ITEMS.
        //
        // v2.0.0 tokenised names and matched by word-set overlap, which killed v1's substring
        // false positives ("hide" inside "Hidden", "root" inside any word containing it). The
        // class header already admitted the cost - "whole-word matching also MISSES fused
        // compounds a substring scan would have caught" - and named a hypothetical armour mod as
        // the victim. It is not hypothetical. It lands on the base game:
        //
        //     AxeBlackMetal        -> Axe / Black / Metal        -> "metal" -> Metal   (0.5 noise)
        //     SwordBlackmetal      -> Sword / Blackmetal         -> no match -> Cloth  (0.1 noise)
        //
        // Same alloy, same tier, five times the difference in noise, decided by nothing but
        // whether the vanilla prefab happens to capitalise the M. Vanilla is inconsistent about
        // it: AxeBlackMetal, KnifeBlackMetal and PickaxeBlackMetal split, while SwordBlackmetal,
        // AtgeirBlackmetal, BattleaxeBlackmetal and ShieldBlackmetal do not. Four of the seven
        // black-metal items in the game were classified as cloth.
        //
        // The same rule also recovers the localisation TOKEN as a usable word source. Valheim's
        // tokens are lowercase and fused ("$item_chestbronze"), so splitting one gave "item" and
        // "chestbronze" and matched nothing - which is why the class header says the token is
        // "nearly useless as a word source". With suffix matching, "chestbronze" yields bronze,
        // and an item whose m_dropPrefab is null (common on modded gear) is no longer stuck at
        // Cloth just for having lost its prefab name.
        //
        // A PREFIX OR A SUFFIX, NEVER THE MIDDLE. That is what keeps this from being v1's
        // substring scan wearing a hat. "Werewolfmail" matches "wolf" (suffix of "werewolf" is
        // not it - but the token splits to "Werewolfmail" as one word, whose suffix is "mail" and
        // whose prefix is "were", so it does NOT match, and the file's Protected flag is the
        // answer there). What it does catch is the fused-material case, which is the one that
        // actually occurs.

        // First keyword present in the current word set, in the array's order, or null. The order
        // is the priority order, so an item named both iron and leather reports iron.
        private static string MatchFirst(string[] keywords)
        {
            // Two passes, not one, and the order matters: an exact whole-word hit anywhere in the
            // name always beats a compound hit on a different keyword. One pass would let
            // "ArmorLeatherBlackmetalTrim" report metal purely because metal is earlier in the
            // array, when a plain "leather" is sitting right there.
            for (int i = 0; i < keywords.Length; i++)
            {
                if (_words.Contains(keywords[i])) return keywords[i];
            }

            for (int i = 0; i < keywords.Length; i++)
            {
                if (MatchesCompound(keywords[i])) return keywords[i];
            }

            return null;
        }

        // True when some token in the current word set is the keyword fused to at least
        // MinCompoundRemainder other characters, at one end or the other.
        private static bool MatchesCompound(string keyword)
        {
            foreach (string word in _words)
            {
                // Equality is the whole-word pass's job; length must exceed the keyword by the
                // remainder floor or this is not a compound worth trusting.
                if (word.Length < keyword.Length + MinCompoundRemainder) continue;

                if (word.EndsWith(keyword, StringComparison.Ordinal)) return true;
                if (word.StartsWith(keyword, StringComparison.Ordinal)) return true;
            }

            return false;
        }

        private static void AddWords(string source, HashSet<string> into)
        {
            if (string.IsNullOrEmpty(source)) return;

            foreach (Match match in WordSplitter.Matches(source))
                into.Add(match.Value.ToLowerInvariant());
        }
    }
}
