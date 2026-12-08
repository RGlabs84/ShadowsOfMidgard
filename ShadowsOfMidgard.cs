using System;
using BepInEx;
using UnityEngine;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // THE ENTRY POINT
    // =====================================================================================
    //
    // One Awake, one Update, one OnDestroy. Nothing else in the mod is a MonoBehaviour, there are
    // no coroutines anywhere (see Scheduler's header for why that is a design rule and not a
    // coincidence), and there is exactly one place that decides the initialisation order.
    //
    // -------------------------------------------------------------------------------------
    // THE AWAKE ORDER IS LOAD-BEARING. EVERY STEP DEPENDS ON THE ONE ABOVE IT.
    // -------------------------------------------------------------------------------------
    //   1. SOMConfig.Init(Config)
    //        Binds every entry, runs the TOML schema migration, and installs the ServerSync locking
    //        entry. FIRST, because four of the five steps below read config.
    //
    //   2. SoMKeys.AssertNoVanillaCollision()
    //        SoM's ZDO keys share one 32-bit GetStableHashCode space with ~700 vanilla ZDOVars
    //        entries. A collision means SoM writing a byte[] digest over, say, a creature's spawn
    //        point - silent, catastrophic and effectively undiagnosable from a bug report. Cheap to
    //        assert once at startup (plan, open item 2). Before anything can write a key.
    //
    //   3. VanillaBind.Probe()
    //        Resolves the capability table and decides whether the patch layer may install at all.
    //        Must precede PatchInstaller, which refuses to run without it. Reflection over loaded
    //        types only, so it is safe this early - unlike LayerMasks.ViewBlock, which is
    //        deliberately lazy because BaseAI.m_viewBlockMask is zero until the first BaseAI.Awake.
    //
    //   4. ArmorDataStore.Init()
    //        AFTER SOMConfig, because it consumes the RebuildArmorData toggle itself. Do NOT also
    //        call RequestRebuild here - that would rebuild twice and clear the one-shot flag from
    //        under the store.
    //
    //   5. PatchInstaller.Install()
    //        Applies the patches and wires the scheduler's act and replication seams. Everything it
    //        needs now exists.
    //
    // The HUD has no init step: it builds itself on the first frame a local player and a vanilla Hud
    // both exist, which on a dedicated server is never.
    //
    // -------------------------------------------------------------------------------------
    // WHAT THIS CLASS DOES NOT DO
    // -------------------------------------------------------------------------------------
    // It does not write Runtime.Active. The Scheduler owns that flag and is its only writer - two
    // writers on one boolean, evaluated at different points in the frame, fight, and the acceptance
    // criterion "with SoM inert the game is byte-for-byte vanilla" is only testable when exactly one
    // component decides. See Scheduler.Tick.
    //
    // It does not check for a world, a player or a ZNet. Scheduler.Tick does that on its own terms
    // and runs its own teardown when a world goes away, so an Update that guessed at world state
    // would be a second, disagreeing opinion about the same question.
    // =====================================================================================

    [BepInPlugin(ModGUID, ModName, ModVersion)]
    [BepInProcess("valheim.exe")]
    [BepInProcess("valheim_server.exe")]
    public class ShadowsOfMidgard : BaseUnityPlugin
    {
        public const string ModGUID = "wubarrk.shadowsofmidgard";
        public const string ModName = "Shadows of Midgard";

        /// <summary>
        /// Comes from version.txt via the SoMResolveVersion MSBuild target, which also ticks the
        /// patch component after every build. Never hardcode a version here - editing version.txt
        /// is the only way to change it, and it is the single source of truth for the assembly
        /// version, the BepInPlugin attribute and the ServerSync version handshake.
        /// </summary>
        public const string ModVersion = SoMBuild.Version;

        public static BepInEx.Logging.ManualLogSource Log;

        /// <summary>The plugin instance, for anything that needs a MonoBehaviour context. Cleared
        /// on teardown so a stale reference cannot outlive a reload.</summary>
        public static ShadowsOfMidgard Instance { get; private set; }

        // Set when Awake completed far enough for Update to be safe. A BepInEx plugin whose Awake
        // threw still gets its Update called every frame afterwards, so without this a single
        // startup failure becomes an exception per frame for the rest of the session.
        private bool _ready;

        private void Awake()
        {
            Log = Logger;
            Instance = this;

            Log.LogInfo($"{ModName} v{ModVersion} awakening from the mists of Ginnungagap...");

            try
            {
                // 1. Config, the TOML migration and the ServerSync admin lock.
                SOMConfig.Init(Config);

                // 2. Prove SoM's ZDO keys do not collide with vanilla's.
                SoMKeys.AssertNoVanillaCollision();

                // 3. Resolve the capability table and decide whether patching is safe.
                VanillaBind.Probe();

                // 4. Armor catalogue. After SOMConfig; it consumes RebuildArmorData itself.
                ArmorDataStore.Init();

                // 5. Patches and the scheduler seams.
                bool patched = PatchInstaller.Install();

                _ready = true;

                Log.LogInfo(patched
                    ? $"{ModName} v{ModVersion} is awake. The shadows are watching."
                    : $"{ModName} v{ModVersion} is awake in READ-ONLY mode: its compatibility surfaces " +
                      "answer and its config is live, but perception is vanilla's. See the capability " +
                      "table above.");
            }
            catch (Exception ex)
            {
                // A plugin that throws out of Awake is a plugin BepInEx logs once and then leaves in
                // an undefined state, still receiving Update. Catch it, say so at a severity that
                // survives a log filter, and make sure nothing further runs.
                _ready = false;
                Runtime.Degrade("the plugin failed to initialise: " + ex.GetType().Name + ": " + ex.Message);
                Log.LogError($"{ModName} failed to initialise and is inert for this session: {ex}");

                try { PatchInstaller.Uninstall(); }
                catch (Exception inner) { Log.LogWarning($"[SoM] rollback after a failed Awake also failed: {inner}"); }
            }
        }

        /// <summary>
        /// THE mod's single Update. Two calls, in this order.
        ///
        /// The scheduler first: it refreshes the registries and the per-player sensing factors, and
        /// the HUD reads both. Reversing them would show the user a frame-old picture for no gain.
        ///
        /// Each is guarded separately. They are independent - a HUD fault must not stop the
        /// simulation, and a simulation fault must not blank the HUD - and both have their own
        /// internal throttled reporters, so this catch is the outermost backstop rather than the
        /// place faults are normally handled.
        /// </summary>
        private void Update()
        {
            if (!_ready) return;

            try { Scheduler.Tick(Time.deltaTime); }
            catch (Exception ex) { Runtime.ReportFault("Plugin.Update.Scheduler", ex); }

            try { StealthHud.Tick(); }
            catch (Exception ex) { Runtime.ReportFault("Plugin.Update.Hud", ex); }
        }

        /// <summary>
        /// Teardown, in the reverse order of Awake.
        ///
        /// PATCHES COME OFF FIRST. A patch body that fires while the registries are being cleared
        /// would find half-torn-down state; with the patches gone, nothing can call in at all.
        /// PatchInstaller.Uninstall also unwires the scheduler seams before unpatching, for the same
        /// reason one level down.
        ///
        /// Scheduler.Shutdown is what clears CreatureRegistry, PlayerRegistry, VegetationSampler,
        /// AwarenessSystem and Pools, in the one order that is correct - CreatureRegistry.Clear
        /// returns every track table to the pool, so Pools.Reset must follow it or the pool drops
        /// its free list and then has tables handed back into an empty one. Calling those five
        /// directly from here would be a second copy of that ordering knowledge.
        /// </summary>
        private void OnDestroy()
        {
            try { PatchInstaller.Uninstall(); }
            catch (Exception ex) { Log?.LogWarning($"[SoM] unpatching during teardown failed: {ex}"); }

            try { StealthHud.Teardown(); }
            catch (Exception ex) { Log?.LogWarning($"[SoM] HUD teardown failed: {ex}"); }

            try { SpriteLoader.Clear(); }
            catch (Exception ex) { Log?.LogWarning($"[SoM] sprite cache teardown failed: {ex}"); }

            try { Scheduler.Shutdown(); }
            catch (Exception ex) { Log?.LogWarning($"[SoM] scheduler teardown failed: {ex}"); }

            try { AlertDriver.Clear(); }
            catch (Exception ex) { Log?.LogWarning($"[SoM] alert driver teardown failed: {ex}"); }

            try { SneakSpeed.Clear(); }
            catch (Exception ex) { Log?.LogWarning($"[SoM] sneak speed teardown failed: {ex}"); }
            try { AllyCall.Clear(); }
            catch (Exception ex) { Log?.LogWarning($"[SoM] ally-call teardown failed: {ex}"); }
            try { Kin.Clear(); }
            catch (Exception ex) { Log?.LogWarning($"[SoM] kin cache teardown failed: {ex}"); }

            try { P_AnimalAI_UpdateAI.Clear(); }
            catch (Exception ex) { Log?.LogWarning($"[SoM] animal act teardown failed: {ex}"); }

            try { BehaviorSystem.Clear(); }
            catch (Exception ex) { Log?.LogWarning($"[SoM] behaviour teardown failed: {ex}"); }

            try { Perception.Clear(); }
            catch (Exception ex) { Log?.LogWarning($"[SoM] perception teardown failed: {ex}"); }

            _ready = false;
            Instance = null;
        }
    }
}
