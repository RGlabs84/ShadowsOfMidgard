// kin-check: offline check of the 2.1.1 call-for-help rule. No game is launched.
//   KinCheck.exe <spawn_data.json>
// 1. Families: Kin.FamilyOf(prefabName) on the vanilla creatures that must share a family, the ones that must not,
//    and every prefab in the libs-Tools spawn export (each must read to a non-empty family word).
// 2. The noise roll: AllyCall.NoiseRoll is repeatable, spreads evenly over creatures spawned together (consecutive
//    ZDO ids), and one minute's answer says nothing about the next minute's.
// Exit 0 PASS, 1 FAIL, 2 could not run.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ShadowsOfMidgard;

namespace KinCheck
{
    static class Program
    {
        static int pass, fail;

        static void Check(bool ok, string what, string detail = "")
        {
            if (ok) pass++; else fail++;
            System.Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}{(detail.Length > 0 ? "  [" + detail + "]" : "")}");
        }

        static int Main(string[] args)
        {
            if (args.Length < 1 || !File.Exists(args[0])) { System.Console.WriteLine("kin-check: usage KinCheck.exe <spawn_data.json>"); return 2; }

            // ---- 1a. Creatures that must be one family.
            string[][] families =
            {
                new[] { "Neck" },
                new[] { "Greydwarf", "Greydwarf_Elite", "Greydwarf_Shaman", "Greydwarf_Frozen", "Greydwarf_Shaman_Frozen", "Greyling" },
                new[] { "Goblin", "GoblinArcher", "GoblinBrute", "GoblinShaman" },
                new[] { "Draugr", "Draugr_Elite", "Draugr_Ranged" },
                new[] { "Skeleton", "Skeleton_Poison", "Skeleton_Swamps", "Skeleton_Mountains", "Skeleton_DeepNorth", "Skeleton_NoArcher" },
                new[] { "Seeker", "SeekerBrute", "SeekerBrood" },
                new[] { "Charred_Melee", "Charred_Archer", "Charred_Twitcher", "Charred_Mage" },
                new[] { "Blob", "BlobElite" },
                new[] { "Dverger", "DvergerAshlands", "DvergerMageFire" },
                new[] { "Boar", "Boar_piggy" },
                new[] { "Wolf", "Wolf_cub" },
                new[] { "Lox", "Lox_Calf" },
                new[] { "Fenring", "Fenring_Cultist" },
                new[] { "JotunWarrior", "JotunWitch" },
                new[] { "Deer", "Deer_White" },
                new[] { "Troll", "Troll_Summoned" },
                new[] { "Neck", "Neck(Clone)" },          // the instance name Unity gives a spawned creature
                new[] { "Wolf", "RRR_Wolf", "TW_Wolf" },  // a mod's tag in front is not the creature
            };
            System.Console.WriteLine("Families that must hold together:");
            foreach (string[] f in families)
            {
                string[] words = f.Select(Kin.FamilyOf).ToArray();
                Check(words.All(w => w.Length > 0 && w == words[0]), string.Join(", ", f), "family " + string.Join("/", words.Distinct()));
            }

            // ---- 1b. Creatures that must NOT be one family. The first row is the player's report.
            string[][] strangers =
            {
                new[] { "Neck", "Boar" }, new[] { "Neck", "Bjorn" }, new[] { "Neck", "Greydwarf" }, new[] { "Neck", "Troll" },
                new[] { "Boar", "Bjorn" }, new[] { "Bjorn", "Unbjorn" }, new[] { "Greydwarf", "Troll" }, new[] { "Boar", "Deer" },
                new[] { "Skeleton", "Draugr" }, new[] { "Draugr", "Blob" }, new[] { "Wolf", "Fenring" }, new[] { "Goblin", "Lox" },
                new[] { "Goblin", "Deathsquito" }, new[] { "Seeker", "Tick" }, new[] { "Seeker", "Gjall" }, new[] { "Serpent", "BonemawSerpent" },
                new[] { "Charred_Melee", "Morgen" }, new[] { "TW_Wolf", "TW_Bear" },
            };
            System.Console.WriteLine("Species that must stay apart:");
            foreach (string[] s in strangers)
                Check(Kin.FamilyOf(s[0]) != Kin.FamilyOf(s[1]), s[0] + " is not " + s[1], Kin.FamilyOf(s[0]) + " / " + Kin.FamilyOf(s[1]));

            // ---- 1c. Every prefab the game spawns reads to a family word; print the table for a human to read.
            string json = File.ReadAllText(args[0]);
            List<string> prefabs = Regex.Matches(json, "\"prefab\"\\s*:\\s*\"([A-Za-z0-9_]+)\"").Cast<Match>()
                .Select(m => m.Groups[1].Value).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
            System.Console.WriteLine($"Spawn export: {prefabs.Count} prefabs in {Path.GetFileName(args[0])}");
            Check(prefabs.Count >= 50, "the spawn export was read", prefabs.Count + " prefabs");
            List<string> unread = prefabs.Where(p => Kin.FamilyOf(p).Length == 0).ToList();
            Check(unread.Count == 0, "every spawned prefab reads to a family word", unread.Count == 0 ? prefabs.Count + " of " + prefabs.Count : string.Join(", ", unread));
            foreach (IGrouping<string, string> g in prefabs.GroupBy(Kin.FamilyOf).Where(g => g.Count() > 1).OrderBy(g => g.Key, StringComparer.Ordinal))
                System.Console.WriteLine($"        {g.Key,-12} = {string.Join(", ", g)}");

            // ---- 2. The noise roll.
            System.Console.WriteLine("Noise roll:");
            const int n = 200000;
            const long user = 76561190000000000L, player = -4821337719L, bucket = 29534000L;
            Check(AllyCall.NoiseRoll(user, 4242u, player, bucket) == AllyCall.NoiseRoll(user, 4242u, player, bucket), "the same bystander, player and minute give the same roll");
            int under10 = 0, bothMinutes = 0, outOfRange = 0, otherPlayer = 0;
            for (uint id = 1; id <= n; id++)
            {
                float r = AllyCall.NoiseRoll(user, id, player, bucket);
                if (r < 0f || r >= 1f) outOfRange++;
                bool now = r < 0.10f;
                if (now) under10++;
                if (now && AllyCall.NoiseRoll(user, id, player, bucket + 1) < 0.10f) bothMinutes++;
                if (now && AllyCall.NoiseRoll(user, id, player + 1, bucket) < 0.10f) otherPlayer++;
            }
            double share = under10 / (double)n, again = bothMinutes / (double)n, other = otherPlayer / (double)n;
            Check(outOfRange == 0, "every roll is in [0, 1)", outOfRange + " outside, of " + n);
            Check(Math.Abs(share - 0.10) < 0.004, "a 10% chance lets about 1 bystander in 10 through", $"{under10} of {n} = {share:P2}, consecutive ZDO ids");
            Check(Math.Abs(again - 0.01) < 0.002, "winning one minute says nothing about the next", $"{bothMinutes} of {n} = {again:P2} won both; independent would be 1%");
            Check(Math.Abs(other - 0.01) < 0.002, "a fight about another player is its own roll", $"{otherPlayer} of {n} = {other:P2} won both; independent would be 1%");

            System.Console.WriteLine($"kin-check: {(fail == 0 ? "PASS" : "FAIL")} - {pass} pass, {fail} fail of {pass + fail} checks");
            return fail == 0 ? 0 : 1;
        }
    }
}
