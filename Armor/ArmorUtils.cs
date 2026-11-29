using System.Collections.Generic;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// The read side of the armour data: what the player is wearing, turned into the two numbers
    /// the stealth formulas consume.
    ///
    /// BOTH METHODS ARE PORTED VERBATIM from v1 (_legacy\Armor\ArmorUtils.cs). Every constant -
    /// 0.1/0.25/0.45 per weight, 0.5/0.25/0.1/0.2 per material, and the Clamp01 on each total -
    /// is v1's. VisibilitySystem multiplies the first by cfg.ArmorVisibility and NoiseSystem
    /// multiplies the second by cfg.ArmorNoise, so these are not internal details: they are the
    /// balance, and every default in "3 - Visibility"/ArmorVisibility and "4 - Noise"/ArmorNoise
    /// was tuned against exactly these numbers. Changing one is a balance change and is out of
    /// this package's scope.
    ///
    /// WHAT CHANGED IS ONLY WHERE THE VERDICT COMES FROM. v1 called into a private in-memory
    /// dictionary that classified on demand and forgot everything at shutdown; these read
    /// <see cref="ArmorDataStore"/>'s reverse index, which is persistent, hand-editable and
    /// versioned. Same question, same arithmetic, an answer the user can correct.
    /// </summary>
    public static class ArmorUtils
    {
        /// <summary>
        /// The stored verdict for one item, or null if SoM has never catalogued it. Kept under
        /// v1's name because it is the accessor every ported call site already uses.
        /// </summary>
        public static ArmorProfile GetArmorProfile(ItemDrop.ItemData item)
        {
            return ArmorDataStore.GetProfile(item);
        }

        // ------------------------------------------------------------
        // TOTAL ARMOR VISIBILITY PENALTY
        // ------------------------------------------------------------

        /// <summary>
        /// How much what the player is wearing adds to how visible they are, 0..1. Heavier gear
        /// is easier to see.
        ///
        /// AN UNCATALOGUED ITEM CONTRIBUTES NOTHING, which is v1's behaviour (a null profile hit
        /// <c>continue</c>) and is also the direction cross-cutting rule 8 demands. Every term
        /// here is ADDITIVE toward being noticed, so the smallest contribution is the one that
        /// produces the least perception - and zero is precisely vanilla, which has no notion of
        /// armour affecting sight at all. Guessing Light (0.1) instead would mean an unknown
        /// modded item makes its wearer MORE visible than vanilla would, on nothing but the fact
        /// that SoM has not seen it before.
        /// </summary>
        public static float GetTotalStealthPenalty(Player player)
        {
            float penalty = 0f;

            List<ItemDrop.ItemData> items = GetInventoryItems(player);
            if (items == null) return penalty;

            for (int i = 0; i < items.Count; i++)
            {
                ItemDrop.ItemData item = items[i];
                if (item == null || !item.m_equipped) continue;

                ArmorProfile profile = GetArmorProfile(item);
                if (profile == null)
                    continue;

                // Heavier armor = more visible
                switch (profile.Weight)
                {
                    case ArmorWeight.Light:
                        penalty += 0.1f;
                        break;

                    case ArmorWeight.Medium:
                        penalty += 0.25f;
                        break;

                    case ArmorWeight.Heavy:
                        penalty += 0.45f;
                        break;
                }
            }

            return Mathf.Clamp01(penalty);
        }

        // ------------------------------------------------------------
        // TOTAL ARMOR NOISE PENALTY
        // ------------------------------------------------------------

        /// <summary>
        /// How much noise what the player is wearing makes, 0..1. Metal rattles, cloth does not.
        ///
        /// AN UNCATALOGUED ITEM CONTRIBUTES NOTHING, for the same reason as above: noise is
        /// additive toward being heard, so zero is the least-perceived answer and is what vanilla
        /// would do. Note that this is a different question from the <c>default</c> branch below,
        /// which answers for an item SoM HAS classified into a material with no explicit case -
        /// there the 0.2 is v1's deliberate middle value and is kept exactly.
        ///
        /// That default branch was unreachable in v1: its classifier only ever produced Metal,
        /// Leather or Cloth, and so does this one. It is live now because a user can type
        /// "Material": "Bone" into SoM_ArmorData.json by hand, which is the entire point of the
        /// file existing.
        /// </summary>
        public static float GetTotalArmorNoise(Player player)
        {
            float noise = 0f;

            List<ItemDrop.ItemData> items = GetInventoryItems(player);
            if (items == null) return noise;

            for (int i = 0; i < items.Count; i++)
            {
                ItemDrop.ItemData item = items[i];
                if (item == null || !item.m_equipped) continue;

                ArmorProfile profile = GetArmorProfile(item);
                if (profile == null)
                    continue;

                // Material determines noise
                switch (profile.Material)
                {
                    case ArmorMaterial.Metal:
                        noise += 0.5f;
                        break;

                    case ArmorMaterial.Leather:
                        noise += 0.25f;
                        break;

                    case ArmorMaterial.Cloth:
                        noise += 0.1f;
                        break;

                    default:
                        noise += 0.2f;
                        break;
                }
            }

            return Mathf.Clamp01(noise);
        }

        /// <summary>
        /// The player's whole inventory list, to be filtered on <c>m_equipped</c> by the caller.
        ///
        /// WHY NOT Inventory.GetEquippedItems(). It allocates: vanilla's implementation is
        /// <c>new List&lt;ItemData&gt;()</c> followed by the same <c>m_equipped</c> filter this
        /// does, and both methods above are called per player per evaluation. GetAllItems returns
        /// the live backing list, so the two loops here walk exactly the same items vanilla would
        /// have handed back, with no garbage. The SET of items considered is unchanged from v1 -
        /// weapons, shields and torches included, which is what v1 counted and therefore what the
        /// balance assumes.
        /// </summary>
        private static List<ItemDrop.ItemData> GetInventoryItems(Player player)
        {
            if (player == null) return null;

            Inventory inventory = player.GetInventory();
            return inventory?.GetAllItems();
        }
    }
}
