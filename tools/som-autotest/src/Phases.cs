// Shadows of Midgard 2.1.0's in-game phases. Single player: the host is the server, so synced settings are ours to set.
//   S  sneak speed: measured ground speed, crouched, at Sneak 0 and 100, with SNEAKer installed, in five set-ups
//   C  ally calls: a forced-alert greydwarf calls three allies that cannot sense the player themselves; they are alerted,
//      handed the player, KEEP it (the seeded track), walk towards the player, and the call does not repeat every frame
//   K  own kind (2.1.1): a forced-alert Neck beside two Necks and two Boars. Chance 0: only the Necks come. Chance 100:
//      the Boars come too. EnableCallForHelp off: nobody is called
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using ShadowsOfMidgard;
using UnityEngine;

namespace SoMAutoTest
{
    public partial class AutoTest
    {
        const string SomGuid = "wubarrk.shadowsofmidgard";
        const string SneakerGuid = "blacks7ar.SNEAKer";

        // ------------------------------------------------------------------------------------------ config helpers

        static ConfigEntryBase Entry(string guid, string section, string key)
        {
            ConfigFile cfg = Chainloader.PluginInfos[guid].Instance.Config;
            foreach (ConfigDefinition def in cfg.Keys)
                if (def.Section == section && def.Key == key) return cfg[def];
            return null;
        }

        static void SetEntry(string guid, string section, string key, object value)
        {
            ConfigEntryBase e = Entry(guid, section, key);
            if (e == null) { Log($"config {guid} [{section}] {key}: NOT FOUND"); return; }
            if (e.SettingType.IsEnum) value = System.Enum.Parse(e.SettingType, value.ToString());
            e.BoxedValue = value;
            Log($"config {guid} [{section}] {key} = {e.BoxedValue}");
        }

        static void SomSet(string key, object v) => SetEntry(SomGuid, "10 - Sneak Speed", key, v);
        static bool HaveSneaker => Chainloader.PluginInfos.ContainsKey(SneakerGuid);
        static void SneakerOn(bool on) { if (HaveSneaker) SetEntry(SneakerGuid, "2- General", "Enable Mod", on ? "On" : "Off"); }

        // ------------------------------------------------------------------------------------------ driving the player

        static bool driving;
        static Vector3 driveDir;

        /// <summary>Feeds "forward, crouched" every frame while <see cref="driving"/> (the PlayerController is off), and keeps
        /// stamina full so the sneak never stops for lack of it.</summary>
        IEnumerator Drive()
        {
            while (!finished)
            {
                Player p = Player.m_localPlayer;
                if (driving && p != null)
                {
                    Face(driveDir);
                    p.SetControls(new Vector3(0f, 0f, 1f), false, false, false, false, false, false, false, false, false, false);
                    if (!p.m_crouchToggled) p.SetCrouch(true);
                    p.m_stamina = p.GetMaxStamina();
                }
                yield return null;
            }
        }

        static float SetSneak(float level)
        {
            Player p = Player.m_localPlayer;
            p.GetSkills().GetSkill(Skills.SkillType.Sneak).m_level = level;
            return p.GetSkillFactor(Skills.SkillType.Sneak);
        }

        static float lastSpeed;
        static bool lastCrouched, lastStalled;

        /// <summary>Crouched ground speed over 3 s, after 1.5 s to settle, from a fixed start along a fixed heading.</summary>
        IEnumerator Measure(float level, Vector3 start, Vector3 dir)
        {
            Player p = Player.m_localPlayer;
            driving = false;
            yield return PlaceAt(start, dir);
            SetSneak(level);
            driveDir = dir;
            p.SetCrouch(true);
            driving = true;
            yield return Sec(1.5f);
            Vector3 a = p.transform.position;
            int crouchedFrames = 0, frames = 0;
            float t0 = Time.time;
            Vector3 mid = a;
            float slowest = float.MaxValue;
            while (Time.time - t0 < 3f)
            {
                frames++;
                if (p.IsCrouching()) crouchedFrames++;
                yield return null;
                if (frames % 30 == 0)
                {
                    Vector3 now = p.transform.position;
                    slowest = Mathf.Min(slowest, new Vector2(now.x - mid.x, now.z - mid.z).magnitude);
                    mid = now;
                }
            }
            Vector3 b = p.transform.position;
            float dt = Time.time - t0;
            driving = false;
            p.SetControls(Vector3.zero, false, false, false, false, false, false, false, false, false, false);
            lastSpeed = new Vector2(b.x - a.x, b.z - a.z).magnitude / dt;
            lastCrouched = frames > 0 && crouchedFrames >= frames * 0.9f;
            // Stalled: a 30-frame stretch with almost no ground covered while the speed overall says it should move.
            lastStalled = slowest < 0.02f && lastSpeed < 0.5f;
            Log($"  sneak {level:0}: {lastSpeed:0.00} m/s over {dt:0.00} s, {V(a)} -> {V(b)} (crouched {crouchedFrames}/{frames} frames, " +
                $"encumbered {p.IsEncumbered()}, slowest 30 frames {slowest:0.00} m, stalled {lastStalled})");
        }

        static float d1, d2;
        static bool stalled;

        /// <summary>A speed check that cannot be judged because the player stopped against something.</summary>
        static void SpeedCheck(bool ok, string name, string detail)
        {
            if (stalled) Result("SKIP", name, "NOT ASSESSED, the player stopped against something: " + detail);
            else Check(ok, name, detail);
        }

        /// <summary>Speed at Sneak 100 minus speed at Sneak 0, for the current config, as one named result.</summary>
        IEnumerator Delta(string label, Vector3 start, Vector3 dir)
        {
            yield return Measure(0f, start, dir);
            float v0 = lastSpeed; bool c0 = lastCrouched, st0 = lastStalled;
            yield return Measure(100f, start, dir);
            float v100 = lastSpeed; bool c100 = lastCrouched, st100 = lastStalled;
            d2 = d1;
            d1 = v100 - v0;
            stalled = st0 || st100;
            Result(stalled ? "SKIP" : c0 && c100 ? "INFO" : "FAIL", label + ": speeds" + (stalled ? " (the player stopped against something: NOT ASSESSED)" : ""), $"Sneak 0 {v0:0.00} m/s, Sneak 100 {v100:0.00} m/s, difference {d1:+0.00;-0.00} m/s; crouched throughout: {c0 && c100}");
        }

        // ------------------------------------------------------------------------------------------ S

        IEnumerator PhaseS()
        {
            Player p = Player.m_localPlayer;
            var pc = p.GetComponent<PlayerController>();
            if (pc != null) pc.enabled = false;
            Coroutine drive = StartCoroutine(Drive());

            // A heading along the flattest line from here, and the same start every time.
            Vector3 start = p.transform.position;
            Vector3 dir = Vector3.forward;
            float best = float.MaxValue;
            // Ground() is terrain only: rocks, trees and bushes are not in it, and run 1 stopped against one at
            // +3 m/s. So a lane must also be clear to a capsule the player's size for its whole length.
            int blockMask = LayerMask.GetMask("Default", "static_solid", "Default_small", "piece", "vehicle");
            int clear = 0;
            for (int i = 0; i < 16; i++)
            {
                Vector3 d = Quaternion.Euler(0f, i * 22.5f, 0f) * Vector3.forward;
                float rise = 0f;
                bool wet = false, blocked = false;
                for (float m = 2f; m <= 26f; m += 2f)
                {
                    rise += Mathf.Abs(Ground(start + d * m) - Ground(start + d * (m - 2f)));
                    if (Ground(start + d * m) < ZoneSystem.instance.m_waterLevel + 0.5f) wet = true;
                    Vector3 a = OnGround(start + d * (m - 2f)) + Vector3.up * 0.5f;
                    if (Physics.CapsuleCast(a, a + Vector3.up * 0.9f, 0.45f, d, 2f, blockMask, QueryTriggerInteraction.Ignore)) blocked = true;
                }
                if (!wet && !blocked) clear++;
                if (!wet && !blocked && rise < best) { best = rise; dir = d; }
            }
            if (clear == 0) { Result("SKIP", "S sneak lane", "no clear, dry 26 m lane in 16 headings from the spawn"); yield break; }
            Log($"sneak lane: from {V(start)} heading {V(dir)}, total rise {best:0.0} m over 26 m, {clear} of 16 headings clear");

            float crouch = p.m_crouchSpeed;

            bool sneaker = HaveSneaker;
            float s1 = 0f;
            SomSet("SkillScaledSneakSpeed", true); SomSet("StepAsideForSNEAKer", true); SomSet("MaxSneakSpeedBonus", 3f);
            if (sneaker)
            {
                // S1  SNEAKer on, step aside on: SNEAKer's +3 only, SoM adds nothing
                SneakerOn(true);
                yield return Sec(0.5f);
                SetSneak(100f);
                Check(SneakSpeed.Bonus(p) == 0f, "S1 SoM bonus with SNEAKer on", $"SoM bonus at Sneak 100 = {SneakSpeed.Bonus(p):0.00} (want 0: SNEAKer has it)");
                yield return Delta("S1 SNEAKer only", start, dir);
                s1 = d1;
                SpeedCheck(s1 > 2f, "S1 the skill makes sneaking faster", $"+{s1:0.00} m/s at Sneak 100 (SNEAKer's +3, through the game's own speed modifiers)");

                // S2  step aside off: both bonuses add
                SomSet("StepAsideForSNEAKer", false);
                yield return Sec(0.5f);
                SetSneak(100f);
                Check(Mathf.Abs(SneakSpeed.Bonus(p) - 3f) < 0.01f, "S2 SoM bonus with step-aside off", $"SoM bonus at Sneak 100 = {SneakSpeed.Bonus(p):0.00} (want 3)");
                yield return Delta("S2 SNEAKer + SoM", start, dir);
                float s2 = d1;
                SpeedCheck(Mathf.Abs(s2 - 2f * s1) <= 0.15f * 2f * s1, "S2 both bonuses add up", $"+{s2:0.00} m/s, want about twice S1 ({2f * s1:0.00})");
            }
            else
            {
                Result("SKIP", "S1 SNEAKer alone", "SNEAKer is not in the test profile (NOT ASSESSED)");
                Result("SKIP", "S2 SNEAKer + SoM add up", "SNEAKer is not in the test profile (NOT ASSESSED)");
            }

            // S3  SNEAKer switched off in its own config (or absent), step aside on: SoM gives the bonus
            SomSet("StepAsideForSNEAKer", true); SneakerOn(false);
            yield return Sec(0.5f);
            SetSneak(50f);
            Check(Mathf.Abs(SneakSpeed.Bonus(p) - 1.5f) < 0.01f, sneaker ? "S3 SoM bonus at Sneak 50 with SNEAKer off" : "S3 SoM bonus at Sneak 50", $"SoM bonus = {SneakSpeed.Bonus(p):0.00} (want 1.5: half of 3)");
            yield return Delta("S3 SoM only", start, dir);
            float s3 = d1;
            if (sneaker) SpeedCheck(Mathf.Abs(s3 - s1) <= 0.15f * s1, "S3 SoM alone matches SNEAKer alone", $"+{s3:0.00} m/s, want about S1 ({s1:0.00})");
            else SpeedCheck(s3 > 2f, "S3 the skill makes sneaking faster (SoM alone)", $"+{s3:0.00} m/s at Sneak 100 (want more than 2 of the configured +3)");

            // S4  both off: the skill changes nothing
            SomSet("SkillScaledSneakSpeed", false);
            yield return Sec(0.5f);
            yield return Delta("S4 neither", start, dir);
            SpeedCheck(Mathf.Abs(d1) < 0.3f, "S4 no bonus with both off", $"{d1:+0.00;-0.00} m/s (want about 0)");

            // S5  SoM on, over-encumbered: no bonus
            SomSet("SkillScaledSneakSpeed", true);
            float carry = p.m_maxCarryWeight;
            p.m_maxCarryWeight = -1f;
            yield return Sec(0.5f);
            SetSneak(100f);
            Check(p.IsEncumbered() && SneakSpeed.Bonus(p) == 0f, "S5 no SoM bonus when encumbered", $"encumbered {p.IsEncumbered()}, SoM bonus {SneakSpeed.Bonus(p):0.00}");
            yield return Delta("S5 encumbered", start, dir);
            SpeedCheck(Mathf.Abs(d1) < 0.3f, "S5 encumbered speed ignores the skill", $"{d1:+0.00;-0.00} m/s (want about 0)");
            p.m_maxCarryWeight = carry;

            // Back to the shipped defaults.
            SneakerOn(true); SomSet("StepAsideForSNEAKer", true); SomSet("MaxSneakSpeedBonus", 3f);
            SetSneak(0f);
            Log($"m_crouchSpeed {crouch:0.00}");
            driving = false;
            StopCoroutine(drive);
            if (pc != null) pc.enabled = true;
            yield return PlaceAt(start, dir);
        }

        // ------------------------------------------------------------------------------------------ C

        static readonly List<MonsterAI> spawned = new List<MonsterAI>();

        static MonsterAI Spawn(string prefab, Vector3 at, Vector3 facing)
        {
            GameObject go = ZNetScene.instance.GetPrefab(prefab);
            if (go == null) return null;
            Vector3 pos = OnGround(at) + Vector3.up * 0.3f;
            GameObject inst = Object.Instantiate(go, pos, Quaternion.LookRotation(facing));
            MonsterAI ai = inst.GetComponent<MonsterAI>();
            if (ai != null) spawned.Add(ai);
            return ai;
        }

        static bool TrackOf(MonsterAI ai, long playerId, out Track trk)
        {
            trk = default;
            if (!CreatureRegistry.TryGet(ai, out CreatureState cs) || cs == null || cs.Tracks == null) return false;
            if (!cs.Tracks.TryGet(playerId, out int slot)) return false;
            trk = cs.Tracks.At(slot);
            return true;
        }

        static string AllyState(MonsterAI a, Player p, long pid)
        {
            bool has = TrackOf(a, pid, out Track t);
            return $"alerted {a.IsAlerted()}, target {(a.GetTargetCreature() == p ? "player" : a.GetTargetCreature() == null ? "none" : a.GetTargetCreature().m_name)}, " +
                   $"track {(has ? t.State + $" det {t.Detection:0.00}" : "none")}, {Vector3.Distance(a.transform.position, p.transform.position):0.0} m";
        }

        IEnumerator PhaseC()
        {
            Player p = Player.m_localPlayer;
            long pid = PlayerRegistry.IdOf(p);
            Vector3 home = p.transform.position;

            // East along the lane the land allows; the player stands still and is never sensed by the allies.
            Vector3 east = Vector3.right;
            Vector3 callerAt = home + east * 12f;
            MonsterAI caller = Spawn("Greydwarf", callerAt, -east);
            var allies = new List<MonsterAI>();
            for (int i = 0; i < 3; i++)
                allies.Add(Spawn("Greydwarf", callerAt + east * 18f + Vector3.forward * (i - 1) * 3f, east));   // ~30 m from the player, facing away
            if (caller == null || allies.Any(a => a == null)) { Result("FAIL", "spawn greydwarfs", "prefab Greydwarf missing"); yield break; }
            Log($"caller at {V(caller.transform.position)}, allies at {string.Join(" ", allies.Select(a => V(a.transform.position)))}");

            // Directives, owner-side: the allies' own senses shrink to the minimum (0.1: ~4 m sight), so only a call can
            // alert them; the caller starts the same way for the baseline.
            yield return Sec(1f);
            foreach (MonsterAI a in allies.Append(caller)) a.m_nview.GetZDO().Set(SoMKeys.SenseRangeMulHash, 0.1f);
            yield return WaitFor(() => allies.Append(caller).All(a => CreatureRegistry.TryGet(a, out CreatureState cs) && cs != null && cs.Drivable), 10f);
            Check(waitOk, "C creatures registered with SoM", string.Join("; ", allies.Append(caller).Select(a => CreatureRegistry.TryGet(a, out CreatureState cs) && cs != null ? $"drivable {cs.Drivable}" : "not registered")));

            // Baseline: 10 s, nobody alerted, nobody targets the player.
            int req0 = AllyCall.Requested;
            bool baselineQuiet = true;
            float tb = Time.time;
            while (Time.time - tb < 10f)
            {
                if (allies.Any(a => a.IsAlerted() || a.GetTargetCreature() == p)) baselineQuiet = false;
                yield return Sec(0.25f);
            }
            Check(baselineQuiet, "C baseline: allies cannot sense the player", string.Join(" | ", allies.Select(a => AllyState(a, p, pid))));
            if (!baselineQuiet) { Result("SKIP", "C the call", "the allies were already alerted, so a call could not be told apart"); yield return Cleanup(); yield break; }

            // The call: the caller gets its senses back and a forced alert.
            ZDO cz = caller.m_nview.GetZDO();
            cz.Set(SoMKeys.SenseRangeMulHash, 1f);
            cz.Set(SoMKeys.ForceAlertHash, 1);
            float tc = Time.time;
            yield return WaitFor(() => AllyCall.Performed > 0 && allies.Count(a => a.IsAlerted() && a.GetTargetCreature() == p) >= 2, 12f);
            float took = Time.time - tc;
            CreatureRegistry.TryGet(caller, out CreatureState ccs);
            // Creatures wander during the baseline, so the expected count is the allies within 30 m of the caller NOW.
            int within = allies.Count(a => Vector3.Distance(a.transform.position, caller.transform.position) <= GroupEvaluator.NEARBY_ALLY_RADIUS);
            Check(ccs != null && ccs.Group.NearbyAllyCount >= 1 && ccs.Group.NearbyAllyCount >= within, "C census counted the allies",
                ccs == null ? "caller not registered" : $"census {ccs.Group.NearbyAllyCount}; test allies within 30 m of the caller now: {within} (other greydwarfs nearby may add to the census)");
            Check(waitOk, "C allies alerted and handed the player", $"after {took:0.0} s; requested {AllyCall.Requested - req0}, performed {AllyCall.Performed}, reached {AllyCall.AlliesReached}, tracks seeded {AllyCall.TracksSeeded} | " +
                string.Join(" | ", allies.Select(a => AllyState(a, p, pid))));
            if (!waitOk) { Log(AllyCall.DebugSummary()); yield return Cleanup(); yield break; }

            // They stay called: 3 s later still alerted, still on the player, their own track agrees. Traced every
            // 0.25 s so a drop can be pinned on SoM (released/lowered counters) or on vanilla (its own timers).
            Vector3[] before = allies.Select(a => a.transform.position).ToArray();
            float tk = Time.time;
            while (Time.time - tk < 3f)
            {
                for (int i = 0; i < allies.Count; i++) Log($"  trace +{Time.time - tk:0.00}s ally{i}: " + Trace(allies[i], p, pid));
                yield return Sec(0.25f);
            }
            int kept = allies.Count(a => a.IsAlerted() && a.GetTargetCreature() == p && TrackOf(a, pid, out Track t) && t.State >= VanillaAlertness.Suspicious);
            Check(kept >= 2, "C allies keep the call (own track agrees)", $"{kept} of 3 still alerted, on the player, with a track | " + string.Join(" | ", allies.Select(a => AllyState(a, p, pid))));

            // ... and come for the player.
            yield return Sec(3f);
            int closer = 0;
            for (int i = 0; i < allies.Count; i++)
            {
                float was = Vector3.Distance(before[i], home), now = Vector3.Distance(allies[i].transform.position, home);
                if (now < was - 3f) closer++;
            }
            Check(closer >= 2, "C allies converge on the player", $"{closer} of 3 at least 3 m closer after 6 s | " + string.Join(" | ", allies.Select(a => AllyState(a, p, pid))));

            // One call per cooldown, not one per frame: count requests over 12 s with the caller held alert.
            int r1 = AllyCall.Requested;
            yield return Sec(12f);
            int calls = AllyCall.Requested - r1;
            int toldCallers = allies.Count(a => TrackOf(a, pid, out Track t) && t.Told);
            Check(toldCallers >= 2, "C called allies are marked told (they will not relay)", $"{toldCallers} of 3 told");
            Check(calls <= 5, "C a call fires once per cooldown, and is not relayed", $"{calls} call(s) in 12 s (cooldown 3 s Engaged / 4.5 s Alerted; before the fix this would be one per frame) | {AllyCall.DebugSummary()}");
            Result("INFO", "C a call raised about a second player survives", "not checked in single player: it is phase P of the two-player test (run-mp.ps1)");

            yield return Shot("C-allies", allies[0].transform.position);
            yield return Cleanup();
        }

        // ------------------------------------------------------------------------------------------ K

        /// <summary>How phase K changes a synced setting. Single player: this process is the server, so it sets its own entry
        /// (LocalSet). Two parties (Multiplayer.cs): the SERVER sets it and the phase waits for the value to arrive (ServerSet).</summary>
        static System.Func<string, string, string, IEnumerator> KSet = LocalSet;

        static IEnumerator LocalSet(string section, string key, string text)
        {
            ConfigEntryBase e = Entry(SomGuid, section, key);
            if (e == null) { Log($"config [{section}] {key}: NOT FOUND"); yield break; }
            e.SetSerializedValue(text);
            Log($"config [{section}] {key} = {e.GetSerializedValue()} (set here)");
        }

        static bool Called(MonsterAI a, Player p) => a != null && a.IsAlerted() && a.GetTargetCreature() == p;

        /// <summary>2.1.1: a call goes to the caller's own kind. A forced-alert Neck stands with two Necks and two Boars, none of
        /// which can sense the player themselves. With the other-species chance at 0 only the Necks come; at 100 the Boars
        /// come too; with calls switched off nobody is called at all.</summary>
        IEnumerator PhaseK()
        {
            Player p = Player.m_localPlayer;
            long pid = PlayerRegistry.IdOf(p);
            Vector3 home = p.transform.position;
            Vector3 east = Vector3.right;
            Vector3 callerAt = home + east * 12f;

            yield return KSet("1 - Systems", "EnableCallForHelp", "true");
            yield return KSet("2 - StealthBrain", "OtherSpeciesCallChance", "0");

            MonsterAI caller = Spawn("Neck", callerAt, -east);
            var kin = new List<MonsterAI>();
            var others = new List<MonsterAI>();
            for (int i = 0; i < 2; i++) kin.Add(Spawn("Neck", callerAt + east * 16f + Vector3.forward * (i == 0 ? -2f : 2f), east));
            for (int i = 0; i < 2; i++) others.Add(Spawn("Boar", callerAt + east * 16f + Vector3.forward * (i == 0 ? -7f : 7f), east));
            var all = kin.Concat(others).Append(caller).ToList();
            if (all.Any(a => a == null)) { Result("FAIL", "K spawn necks and boars", "prefab Neck or Boar missing, or not a MonsterAI"); yield return Cleanup(); yield break; }

            Check(Kin.SameFamily(caller.m_character, kin[0].m_character) && !Kin.SameFamily(caller.m_character, others[0].m_character),
                "K a Neck is a Neck's kin and a Boar is not",
                $"families: {Kin.FamilyOf(caller.m_character)} / {Kin.FamilyOf(kin[0].m_character)} / {Kin.FamilyOf(others[0].m_character)}; " +
                $"vanilla says enemies? neck-boar {BaseAI.IsEnemy(caller.m_character, others[0].m_character)}");

            yield return Sec(1f);
            foreach (MonsterAI a in all) a.m_nview.GetZDO().Set(SoMKeys.SenseRangeMulHash, 0.1f);
            yield return WaitFor(() => all.All(a => CreatureRegistry.TryGet(a, out CreatureState cs) && cs != null && cs.Drivable), 10f);
            Check(waitOk, "K creatures registered with SoM", string.Join("; ", all.Select(a => CreatureRegistry.TryGet(a, out CreatureState cs) && cs != null ? $"drivable {cs.Drivable}" : "not registered")));

            bool quiet = true;
            float tb = Time.time;
            while (Time.time - tb < 6f)
            {
                if (kin.Concat(others).Any(a => a.IsAlerted() || a.GetTargetCreature() == p)) quiet = false;
                yield return Sec(0.25f);
            }
            Check(quiet, "K baseline: nobody can sense the player", string.Join(" | ", kin.Concat(others).Select(a => AllyState(a, p, pid))));
            if (!quiet) { Result("SKIP", "K the call", "a creature was already alerted, so a call could not be told apart"); yield return Cleanup(); yield break; }

            // ---- K1: chance 0. The Necks come, the Boars do not.
            int came0 = AllyCall.BystandersReached, deaf0 = AllyCall.BystandersDeaf, perf0 = AllyCall.Performed;
            ZDO cz = caller.m_nview.GetZDO();
            cz.Set(SoMKeys.SenseRangeMulHash, 1f);
            cz.Set(SoMKeys.ForceAlertHash, 1);
            yield return WaitFor(() => AllyCall.Performed > perf0 && kin.All(a => Called(a, p)), 12f);
            Check(waitOk, "K its own kind answers the call", $"{kin.Count(a => Called(a, p))} of {kin.Count} Necks alerted and on the player | " + string.Join(" | ", kin.Select(a => AllyState(a, p, pid))));
            if (!waitOk) { Log(AllyCall.DebugSummary()); yield return Cleanup(); yield break; }

            CreatureRegistry.TryGet(caller, out CreatureState ccs);
            int kinNear = kin.Count(a => Vector3.Distance(a.transform.position, caller.transform.position) <= GroupEvaluator.NEARBY_ALLY_RADIUS);
            int boarsNear = others.Count(a => Vector3.Distance(a.transform.position, caller.transform.position) <= GroupEvaluator.NEARBY_ALLY_RADIUS);
            int census = ccs != null ? AllyCall.CountAllies(ccs) : -1;
            if (boarsNear == 0) Result("SKIP", "K the census counts its own kind only", "no test Boar within 30 m of the caller, so the count could not tell kin from others (NOT ASSESSED)");
            else Check(census >= kinNear && census < kinNear + boarsNear,
                "K the census counts its own kind only", $"census {census}; test Necks within 30 m {kinNear}, test Boars within 30 m {boarsNear} (a wild Neck nearby may add one)");

            // Two more shouts' worth of time (cooldown 3 s Engaged / 4.5 s Alerted): the Boars must still be out of it.
            bool boarsOut = true;
            float tq = Time.time;
            while (Time.time - tq < 9f)
            {
                if (others.Any(a => a.IsAlerted() || a.GetTargetCreature() == p)) boarsOut = false;
                yield return Sec(0.25f);
            }
            Check(boarsOut && AllyCall.BystandersReached == came0, "K another species is not called (chance 0)",
                $"boars called {others.Count(a => Called(a, p))} of {others.Count}; other species came {AllyCall.BystandersReached - came0}, ignored {AllyCall.BystandersDeaf - deaf0} | " +
                string.Join(" | ", others.Select(a => AllyState(a, p, pid))));
            Check(AllyCall.BystandersDeaf > deaf0, "K the boars were in range and were passed over", $"{AllyCall.BystandersDeaf - deaf0} time(s) a creature of another species was in range of a call and left alone");

            // ---- K2: chance 100. The same Boars now hear it.
            yield return KSet("2 - StealthBrain", "OtherSpeciesCallChance", "100");
            yield return WaitFor(() => others.Count(a => Called(a, p)) >= Mathf.Max(1, boarsNear), 14f);
            Check(waitOk && AllyCall.BystandersReached > came0, "K at chance 100 the other species comes too",
                $"boars called {others.Count(a => Called(a, p))} of {others.Count} ({boarsNear} were within 30 m); other species came {AllyCall.BystandersReached - came0} | " +
                string.Join(" | ", others.Select(a => AllyState(a, p, pid))));

            // ---- K3: the switch. On, the caller keeps shouting; off, it stops.
            int r0 = AllyCall.Requested;
            yield return Sec(10f);
            int callsOn = AllyCall.Requested - r0;
            yield return KSet("1 - Systems", "EnableCallForHelp", "false");
            yield return Sec(1f);
            int r1 = AllyCall.Requested, p1 = AllyCall.Performed;
            yield return Sec(10f);
            int callsOff = AllyCall.Requested - r1, performedOff = AllyCall.Performed - p1;
            if (callsOn == 0) Result("SKIP", "K EnableCallForHelp off stops the calls", "the caller made no call in 10 s with the switch on, so off could not be told apart (NOT ASSESSED)");
            else Check(callsOff == 0 && performedOff == 0, "K EnableCallForHelp off stops the calls", $"{callsOn} call(s) in 10 s switched on; {callsOff} requested and {performedOff} performed in 10 s switched off");

            yield return KSet("1 - Systems", "EnableCallForHelp", "true");
            yield return KSet("2 - StealthBrain", "OtherSpeciesCallChance", "10");
            yield return Shot("K-own-kind", caller.transform.position);
            yield return Cleanup();
        }

        static string Trace(MonsterAI a, Player p, long pid)
        {
            CreatureRegistry.TryGet(a, out CreatureState cs);
            string intent = cs != null && cs.Intent.Valid ? $"{cs.Intent.Action}/{cs.Intent.State}" : "none";
            return AllyState(a, p, pid) +
                   $" | vanilla sensed {a.m_timeSinceSensedTargetCreature:0.0}s attack {a.m_timeSinceAttacking:0.0}s chase {a.m_maxChaseDistance:0.0} fromSpawn {Vector3.Distance(a.m_spawnPoint, a.transform.position):0.0}" +
                   $" huntPlayer {a.HuntPlayer()} static {(a.m_targetStatic != null)} | SoM intent {intent} released {BehaviorSystem._targetsReleased} lowered {AlertDriver._lowers}";
        }

        static IEnumerator Cleanup()
        {
            foreach (MonsterAI a in spawned)
                if (a != null && a.m_nview != null && a.m_nview.IsValid()) ZNetScene.instance.Destroy(a.gameObject);
            spawned.Clear();
            yield return Sec(1f);
        }
    }
}
