// SoMAutoTest, two parties: a dedicated server and one real client (tools/som-autotest/run-mp.ps1).
// Copied from Njord's tools/njord-autotest/src/Multiplayer.cs (Autotester Standard v2, section 5): the server role, the one command
// RPC, the join by address, the stop-with-a-save.
//
// Two clients on one Steam account would show the server the same Steam id, so the SERVER plays the second party. For Shadows of
// Midgard that means two things a single-player run cannot show:
//   M  the server's settings win. The server sets the two call-for-help settings (2.1.1); this client, which is NOT an admin, gets
//      them on join and again when the server changes them mid-session, and its own change does not reach the server.
//   K  phase K again (a Neck, two Necks, two Boars), with every setting changed BY THE SERVER, on creatures this client owns.
//   P  two players near one creature. The server puts a STAND-IN second player in the world: a Player ZDO it owns, which this client
//      builds as an ordinary remote player (the server never builds it: a dedicated server's own area is pinned far away,
//      libs-Tools HEADLESS-AND-EMPTY-SERVER-FACTS.md section 7). The caller's first track (this player, out of its sight) carries
//      the call for help; its second (the stand-in, in its face) has the higher detection and wins the pass. The call must survive
//      (PatchInstaller.OnDecision, 2.1.0), which until now was "NOT ASSESSED: needs two players".
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using ServerSync;
using ShadowsOfMidgard;
using Splatform;
using UnityEngine;

namespace SoMAutoTest
{
    public partial class AutoTest
    {
        static string MpRole => Environment.GetEnvironmentVariable("SOM_MP_ROLE") ?? "";
        static string MpTarget => Environment.GetEnvironmentVariable("SOM_MP_TARGET");

        const long StandInId = 770077001L;          // the stand-in's player id: nobody's character
        const string ServerChanceAtStart = "37";    // what the server holds before the client joins (the shipped default is 10)

        // ------------------------------------------------------------------------------------------ server role

        static void SeedPostfix(ref string __result) => __result = WorldSeed;   // the single-player run's proven ground

        static ZDO standIn;

        IEnumerator MpServerMain()
        {
            phase = "server";
            Log("server role: waiting for the world");
            yield return WaitFor(() => ZNet.instance != null && ZRoutedRpc.instance != null && ZNet.instance.IsServer() && ZDOMan.instance != null, 900f);
            if (!waitOk) { Result("FAIL", "server up", "no ZNet within 900 s"); yield break; }

            ConfigEntryBase chance = Entry(SomGuid, "2 - StealthBrain", "OtherSpeciesCallChance");
            if (chance != null) chance.SetSerializedValue(ServerChanceAtStart);
            Check(chance != null && chance.GetSerializedValue() == ServerChanceAtStart, "server holds its own value before anyone joins",
                chance == null ? "OtherSpeciesCallChance not found in the server's config" : $"OtherSpeciesCallChance = {chance.GetSerializedValue()} on the server (default 10)");
            Check(SOMConfig.Sync.IsSourceOfTruth, "the server is the source of truth", $"IsSourceOfTruth {SOMConfig.Sync.IsSourceOfTruth}");

            ZRoutedRpc.instance.Register<string>("SoMMP_Cmd", (sender, cmd) => Self.StartCoroutine(Flat(ServerDo(sender, cmd), "server command")));
            Result("PASS", "server up", $"listening for SoMMP_Cmd; session {ZDOMan.GetSessionID()}");

            // A hidden Windows server cannot be sent Ctrl+C: the runner drops stop-request.txt, the server saves and quits (Njord's way).
            string stopReq = Path.Combine(Out, "stop-request.txt"), stopSaved = Path.Combine(Out, "stop-saved.txt");
            while (!finished)
            {
                yield return Sec(1f);
                if (!File.Exists(stopReq)) continue;
                try { File.Delete(stopReq); } catch { }
                string how;
                try { ZNet.instance.Save(true); how = "saved (ZNet.Save sync)"; }
                catch (Exception e) { how = "save threw: " + e.Message; }
                Log("server: stop requested; " + how);
                try { File.WriteAllText(stopSaved, how + "\n"); } catch { }
                yield return Sec(2f);
                Application.Quit();
                yield break;
            }
        }

        static IEnumerator ServerDo(long sender, string cmd)
        {
            Log($"server: command from {sender}: {cmd}");
            int sp = cmd.IndexOf(' ');
            string verb = sp < 0 ? cmd : cmd.Substring(0, sp), rest = sp < 0 ? "" : cmd.Substring(sp + 1);
            string reply;
            if (verb == "set" || verb == "get")
            {
                string[] part = rest.Split('|');   // section|key[|value]
                ConfigEntryBase e = part.Length >= 2 ? Entry(SomGuid, part[0], part[1]) : null;
                if (e == null) reply = $"{verb}: no such setting '{rest}'";
                else
                {
                    if (verb == "set" && part.Length >= 3) e.SetSerializedValue(part[2]);
                    reply = $"{verb}: {e.GetSerializedValue()}";
                }
            }
            else if (verb == "standin")
            {
                string[] a = rest.Split(' ');
                var at = new Vector3(float.Parse(a[0], IC), float.Parse(a[1], IC), float.Parse(a[2], IC));
                if (standIn != null && standIn.IsValid()) ZDOMan.instance.DestroyZDO(standIn);
                // A Player ZDO the SERVER owns. CreateNewZDO gives it this session as owner (decompile 1.0.32 ZDOMan.cs:735-743).
                // Not persistent, like a real player's (it must never reach the world save).
                int playerPrefab = "Player".GetStableHashCode();
                standIn = ZDOMan.instance.CreateNewZDO(at, playerPrefab);
                standIn.Persistent = false;
                standIn.Type = ZDO.ObjectType.Default;
                standIn.Distant = false;
                // CreateNewZDO does NOT record the prefab (its hash argument only feeds the portal list): ZNetView.Awake sets it
                // itself (decompile 1.0.32 ZNetView.cs:90-96). Without it the client has a ZDO it cannot build (run 20261208-080457).
                standIn.SetPrefab(playerPrefab);
                standIn.SetRotation(Quaternion.Euler(0f, 270f, 0f));
                standIn.Set(ZDOVars.s_playerID, StandInId);
                standIn.Set(ZDOVars.s_playerName, "SecondPlayer");
                reply = $"standin: {standIn.m_uid.UserID} {standIn.m_uid.ID} owner {standIn.GetOwner()} server {ZDOMan.GetSessionID()}";
            }
            else if (verb == "standin-remove")
            {
                bool had = standIn != null && standIn.IsValid();
                if (had) ZDOMan.instance.DestroyZDO(standIn);
                standIn = null;
                reply = "standin-remove: " + (had ? "removed" : "none");
            }
            else reply = "unknown command " + verb;
            Log("server: " + reply);
            ZRoutedRpc.instance.InvokeRoutedRPC(sender, "SoMMP_Reply", reply);
            yield break;
        }

        // ------------------------------------------------------------------------------------------ client role

        static string mpReply;

        static IEnumerator Ask(string cmd, float timeout = 30f)
        {
            mpReply = null;
            ZRoutedRpc.instance.InvokeRoutedRPC("SoMMP_Cmd", cmd);
            yield return WaitFor(() => mpReply != null, timeout);
            if (mpReply == null) mpReply = "(no reply in " + timeout + " s)";
            Log($"asked '{cmd}': {mpReply}");
        }

        /// <summary>The server sets a synced setting; wait until this client holds the same value. serverSetOk says whether it arrived.</summary>
        static bool serverSetOk;
        static IEnumerator ServerSet(string section, string key, string text)
        {
            yield return Ask($"set {section}|{key}|{text}");
            ConfigEntryBase e = Entry(SomGuid, section, key);
            yield return WaitFor(() => InForce(e) == text, 15f);
            serverSetOk = waitOk;
            Log($"config [{section}] {key}: server says '{mpReply}', in force on this client {InForce(e)} (set by the SERVER, arrived {serverSetOk})");
        }

        /// <summary>The value a setting has IN FORCE here, as config text. Not GetSerializedValue: on a client that is not the source
        /// of truth ServerSync keeps the client's own value aside and the serialized accessors speak for THAT one (run 20261208-080457:
        /// the server's 0 was in force while the entry still serialized this client's 99).</summary>
        static string InForce(ConfigEntryBase e) => e == null ? "?" : TomlTypeConverter.ConvertToString(e.BoxedValue, e.SettingType);

        IEnumerator MpJoin()
        {
            var profile = EnsureCharacter();
            Game.SetProfile(profile.GetFilename(), profile.m_fileSource);
            string target = MpTarget;
            int c = target.LastIndexOf(':');
            string pw = Environment.GetEnvironmentVariable("SOM_MP_PASSWORD") ?? "";
            typeof(FejdStartup).GetProperty("ServerPassword", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                .GetSetMethod(true).Invoke(null, new object[] { pw });
            ZNet.m_onlineBackend = OnlineBackendType.Steamworks;
            ZNet.SetServer(false, false, false, "", pw, null);
            ZNet.SetServerHost(target.Substring(0, c), int.Parse(target.Substring(c + 1), IC), OnlineBackendType.Steamworks);
            FejdStartup.instance.LoadMainScene();
            float t0 = Time.realtimeSinceStartup;
            yield return WaitFor(() => Player.m_localPlayer != null && ZoneSystem.instance != null && ZoneSystem.instance.IsActiveAreaLoaded() && !Player.m_localPlayer.IsTeleporting(), 600f);
            if (!waitOk) { Result("FAIL", "join", $"not in the server's world within 600 s (status {ZNet.GetConnectionStatus()})"); yield break; }
            Result("PASS", "join (the version handshake let this client in)", $"in {target}'s world after {Time.realtimeSinceStartup - t0:0} s, player {Player.m_localPlayer.GetPlayerID()}");
            ZRoutedRpc.instance.Register<string>("SoMMP_Reply", (sender, r) => mpReply = r);
            yield return Sec(6f);
            Player.m_localPlayer.SetGodMode(true);
            Player.m_localPlayer.SetGhostMode(false);
            inWorld = true;
        }

        IEnumerator MpClientMain()
        {
            yield return RunPhase("J", "join the dedicated server", MpJoin);
            if (!inWorld) yield break;
            yield return RunPhase("M", "the server's settings win: on join, live, and against this client's own change", MpConfig);
            KSet = ServerSet;
            yield return RunPhase("K", "own kind only, with every setting changed by the SERVER", PhaseK);
            KSet = LocalSet;
            yield return RunPhase("P", "two players: a call raised about one survives the other's decision", MpTwoPlayers);
        }

        static float ClientChance => SOMConfig.Active.OtherSpeciesCallChance;

        IEnumerator MpConfig()
        {
            const string S = "2 - StealthBrain", Key = "OtherSpeciesCallChance";
            ConfigSync sync = SOMConfig.Sync;

            yield return WaitFor(() => Mathf.Approximately(ClientChance, float.Parse(ServerChanceAtStart, IC)), 20f);
            Check(waitOk, "M the server's value arrived on join", $"this client runs OtherSpeciesCallChance {ClientChance:0.##}; the server set {ServerChanceAtStart} before the join, the shipped default is 10");
            Check(!sync.IsSourceOfTruth && sync.IsLocked && !sync.IsAdmin, "M this client is not the authority",
                $"source of truth {sync.IsSourceOfTruth}, locked {sync.IsLocked}, admin {sync.IsAdmin} (want false, true, false: the server's adminlist is empty)");

            // This client changes the setting itself. The server must not take it.
            yield return LocalSet(S, Key, "99");
            yield return Sec(3f);
            yield return Ask($"get {S}|{Key}");
            Check(mpReply == "get: " + ServerChanceAtStart, "M a client's own change does not reach the server", $"this client set 99; the server still answers '{mpReply}'");
            Check(Mathf.Approximately(ClientChance, float.Parse(ServerChanceAtStart, IC)), "M a client's own change does not take effect on the client either", $"this client set 99 and still runs {ClientChance:0.##}: the server's value stays in force (ServerSync keeps the client's own value aside)");

            // The server changes it mid-session: it arrives, and replaces what the client set.
            yield return ServerSet(S, Key, "0");
            Check(serverSetOk && Mathf.Approximately(ClientChance, 0f), "M a server change arrives live", $"server set 0; this client now runs {ClientChance:0.##} (it had tried 99 itself)");
            yield return ServerSet("1 - Systems", "EnableCallForHelp", "false");
            Check(serverSetOk && !SOMConfig.Active.EnableCallForHelp, "M the server's switch arrives live", $"server set EnableCallForHelp false; this client runs {SOMConfig.Active.EnableCallForHelp}");
            yield return ServerSet("1 - Systems", "EnableCallForHelp", "true");
            Check(serverSetOk && SOMConfig.Active.EnableCallForHelp, "M and back on", $"this client runs {SOMConfig.Active.EnableCallForHelp}");
        }

        static string Slots(CreatureState cs)
        {
            if (cs == null || cs.Tracks == null) return "no tracks";
            var parts = new List<string>();
            for (int i = 0; i < cs.Tracks.Count; i++) { Track t = cs.Tracks.At(i); parts.Add($"slot {i}: player {t.PlayerId} {t.State} det {t.Detection:0.00}"); }
            return string.Join("; ", parts);
        }

        IEnumerator MpTwoPlayers()
        {
            Player p = Player.m_localPlayer;
            long pid = PlayerRegistry.IdOf(p);
            Vector3 home = p.transform.position;
            Vector3 east = Vector3.right;

            yield return ServerSet("1 - Systems", "EnableCallForHelp", "true");
            yield return ServerSet("2 - StealthBrain", "OtherSpeciesCallChance", "0");

            // NOON, on this client only. The caller must SEE the stand-in, and Shadows of Midgard scores sight from the sun this
            // client renders (RenderSettings.sun). Run 20261208-082926 reached this phase at dusk and the stand-in, 3 m away, was
            // never seen. EnvMan's own debug time of day (decompile 1.0.32 EnvMan.cs:34-37, 358-360) is local and is put back below.
            EnvMan env = EnvMan.instance;
            if (env != null) { env.m_debugTime = 0.5f; env.m_debugTimeOfDay = true; }
            yield return Sec(4f);
            Light sun = RenderSettings.sun;
            Log($"noon set on this client: sun intensity {(sun != null ? sun.intensity.ToString("0.00", IC) : "no sun")}, day fraction {(env != null ? env.GetDayFraction().ToString("0.00", IC) : "?")}");

            // The caller stands 34 m from this player: inside the range at which it keeps a track of them (46 m), too far for it to
            // see a still player (its sight falls to nothing at 40 m). Its allies are 16 m beyond it and can sense nobody.
            Vector3 callerAt = home + east * 34f;
            MonsterAI caller = Spawn("Greydwarf", callerAt, east);
            var allies = new List<MonsterAI>();
            for (int i = 0; i < 3; i++) allies.Add(Spawn("Greydwarf", callerAt + east * 16f + Vector3.forward * (i - 1) * 3f, east));
            if (caller == null || allies.Any(a => a == null)) { Result("FAIL", "P spawn greydwarfs", "prefab Greydwarf missing"); yield return Cleanup(); yield break; }
            yield return Sec(1f);
            foreach (MonsterAI a in allies.Append(caller)) a.m_nview.GetZDO().Set(SoMKeys.SenseRangeMulHash, 0.1f);
            yield return WaitFor(() => allies.Append(caller).All(a => CreatureRegistry.TryGet(a, out CreatureState s) && s != null && s.Drivable), 10f);
            Check(waitOk, "P creatures registered with SoM, owned by this client", string.Join("; ", allies.Append(caller).Select(a => $"owner {a.m_nview.IsOwner()}")));

            // The second player: the server's stand-in, 3 m in front of the caller.
            Vector3 standAt = OnGround(caller.transform.position + east * 3f);
            yield return Ask(string.Format(IC, "standin {0} {1} {2}", standAt.x, standAt.y + 0.2f, standAt.z));
            yield return WaitFor(() => PlayerRegistry.Contains(StandInId), 20f);
            Player second = Player.GetAllPlayers().FirstOrDefault(q => q != null && q != p && PlayerRegistry.IdOf(q) == StandInId);
            Check(waitOk && second != null && !second.m_nview.IsOwner(), "P the server's stand-in is a second player to this client",
                $"server: '{mpReply}'; here: {(second == null ? "no Player instance" : $"a Player at {V(second.transform.position)}, owned by this client {second.m_nview.IsOwner()}")}; players SoM knows {PlayerRegistry.Count}");
            if (!waitOk || second == null) { Result("SKIP", "P a call raised about one player survives the other's decision", "no second player (NOT ASSESSED)"); if (env != null) env.m_debugTimeOfDay = false; yield return Ask("standin-remove"); yield return Cleanup(); yield break; }

            bool quiet = true;
            float tb = Time.time;
            while (Time.time - tb < 5f)
            {
                if (allies.Any(a => a.IsAlerted() || a.GetTargetCreature() != null)) quiet = false;
                yield return Sec(0.25f);
            }
            Check(quiet, "P baseline: the allies sense neither player", string.Join(" | ", allies.Select(a => AllyState(a, p, pid))));

            // The caller gets its senses back and a forced alert: every track it holds is at least Alerted.
            int r0 = AllyCall.Requested, f0 = AllyCall.Performed;
            ZDO cz = caller.m_nview.GetZDO();
            cz.Set(SoMKeys.SenseRangeMulHash, 1f);
            cz.Set(SoMKeys.ForceAlertHash, 1);
            CreatureRegistry.TryGet(caller, out CreatureState ccs);

            // Watch for the order that used to lose the call: the first slot (this player) lower, the second (the stand-in) higher.
            bool hardOrder = false; string hardAt = "";
            float t0 = Time.time;
            while (Time.time - t0 < 20f)
            {
                if (ccs != null && ccs.Tracks != null && ccs.Tracks.TryGet(pid, out int iMe) && ccs.Tracks.TryGet(StandInId, out int iStand))
                {
                    Track me = ccs.Tracks.At(iMe), st = ccs.Tracks.At(iStand);
                    if (iMe < iStand && st.Detection > me.Detection && me.State >= VanillaAlertness.Alerted && st.State >= VanillaAlertness.Alerted && !hardOrder)
                    { hardOrder = true; hardAt = Slots(ccs); r0 = AllyCall.Requested; f0 = AllyCall.Performed; t0 = Time.time; }
                }
                if (hardOrder && Time.time - t0 > 12f) break;
                yield return Sec(0.1f);
            }
            int calls = AllyCall.Requested - r0, performed = AllyCall.Performed - f0;
            int called = allies.Count(a => a.IsAlerted() && a.GetTargetCreature() is Player);
            string state = $"{calls} call(s) requested, {performed} performed in {(hardOrder ? "12" : "20")} s; {called} of 3 allies alerted with a player as target | now {Slots(ccs)} | " +
                           string.Join(" | ", allies.Select(a => $"alerted {a.IsAlerted()}, target {(a.GetTargetCreature() == p ? "this player" : a.GetTargetCreature() == second ? "the stand-in" : a.GetTargetCreature() == null ? "none" : a.GetTargetCreature().m_name)}"));
            if (!hardOrder)
                Result("SKIP", "P a call raised about one player survives the other's decision", "NOT ASSESSED: the caller never held this player first-and-lower with the stand-in second-and-higher | " + state);
            else
            {
                Check(true, "P the caller tracks both players, this one first and lower", hardAt);
                Check(calls >= 1 && performed >= 1, "P a call raised about one player survives the other's decision", state);
                Check(called >= 2, "P the allies answer it", state);
            }

            yield return Shot("P-two-players", caller.transform.position);
            if (env != null) env.m_debugTimeOfDay = false;
            yield return Ask("standin-remove");
            yield return Cleanup();
        }
    }
}
