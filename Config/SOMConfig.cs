using BepInEx.Configuration;
using ServerSync;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Every configurable value in Shadows of Midgard, and the ServerSync handshake that gives
    /// the server authority over the ones that change simulation outcomes.
    ///
    /// WHY THE SERVER MUST OWN THE GAMEPLAY VALUES. In Valheim the client that OWNS a creature
    /// simulates it. Two players with different detection thresholds therefore drive the same
    /// creature differently depending on who happens to own it that second, and SoM's replicated
    /// per-creature state then means different things on different peers. Syncing the numbers is
    /// the minimum requirement for the mod to be coherent in a group.
    ///
    /// WHAT THIS FILE FIXES FROM v1, in order of severity:
    ///   1. AddLockingConfigEntry was never called. ServerSync's IsLocked is computed from that
    ///      entry, so it was permanently false: the server's admin gate was dead code, and every
    ///      non-admin client's own TOML edits were broadcast to the entire server. One client
    ///      could set MaxVisualRange to 5 for everybody. That single missing line is the most
    ///      important thing in this file - see Init.
    ///   2. ModRequired was false, which lets a vanilla client join. A vanilla client that owns
    ///      a mob runs vanilla perception on it while every SoM client assumes SoM's rules for
    ///      the same creature.
    ///   3. Active was assigned on the last line of the binding pass, so any throw during
    ///      binding left it null - and the visibility system answered 1f (maximally visible) on
    ///      null. A config failure meant "every creature sees you perfectly, forever, silently."
    ///      Active is now created at type-load and only ever written into, never replaced.
    ///
    /// Section names, key names and defaults are carried over from v1 unchanged, so an existing
    /// ShadowsOfMidgard.cfg keeps loading with every value the user tuned. New keys are additive.
    /// Anything whose MEANING changed is handled by <see cref="ConfigMigration"/>, not by
    /// renaming it here.
    /// </summary>
    public static class SOMConfig
    {
        /// <summary>
        /// Hand-edited ONLY. Never derive this from ShadowsOfMidgard.ModVersion or version.txt:
        /// the build ticks the patch component on every compile, so a derived minimum version
        /// hard-kicks every connected client on every rebuild, including builds that changed
        /// nothing they could observe. Bump it by hand when the wire format or a replicated
        /// contract breaks - which it did for this release, because v1 wrote nothing but
        /// SoMStealthExempt and this build writes a versioned digest (SoMKeys.ContractVersion).
        ///
        /// IT MUST NEVER EXCEED THE SHIPPING VERSION. ServerSync checks every peer's CurrentVersion
        /// (which IS ShadowsOfMidgard.ModVersion) against this value, so a minimum ABOVE the version
        /// actually shipping fails the handshake for every client AND the server - nobody can
        /// connect to anything, including a build talking to itself. Whenever version.txt moves,
        /// check this line.
        /// </summary>
        /// 2.1.1 (release gate step 5b, hard rule 4): raised from 1.9.9 because two synced settings were added
        /// (EnableCallForHelp, OtherSpeciesCallChance) and the call-for-help rule itself changed. The peer that owns a creature
        /// performs its call, so a 2.1.0 client on a 2.1.1 server would still call every friendly species for the creatures it
        /// owns and would not know the server's two settings. 2.1.1 IS the shipping version, so the rule below holds.
        public const string MinimumRequiredVersion = "2.1.1";

        /// <summary>
        /// The ServerSync channel. Constructing it is enough to install the version handshake:
        /// the constructor creates a VersionCheck whose static constructor schedules the Harmony
        /// patches onto the main thread, which is why nothing here has to call PatchAll.
        /// </summary>
        public static readonly ConfigSync Sync = new ConfigSync(ShadowsOfMidgard.ModGUID)
        {
            DisplayName = ShadowsOfMidgard.ModName,
            CurrentVersion = ShadowsOfMidgard.ModVersion,
            MinimumRequiredVersion = MinimumRequiredVersion,

            // true, not v1's false. With false, MinimumRequiredVersion silently degrades to
            // "0.0.0", the client skips sending its version at all, and IsVersionOk returns true
            // when nothing was received - i.e. a vanilla client joins cleanly. See the class
            // comment for why that is not merely cosmetic for this mod.
            ModRequired = true,
        };

        /// <summary>
        /// The live snapshot every hot path reads. Created at type-load and never replaced, so
        /// it cannot be null at any point in the process's life and a caller may cache the
        /// reference. Binder writes into it; nothing else should.
        /// </summary>
        public static readonly StealthConfigModel Active = new StealthConfigModel();

        /// <summary>
        /// The master switch, read through a null-safe accessor. Runtime.Active must be computed
        /// as (world up AND registry initialised AND this) by whoever owns the scheduler. Config
        /// deliberately does not write Runtime.Active itself - two writers of one flag fight
        /// every frame, and the acceptance criterion "SoM inert means byte-for-byte vanilla"
        /// needs exactly one owner.
        /// </summary>
        public static bool StealthOverrideEnabled => Active.EnableStealthOverride;

        // -----------------------------------------------------------------------------
        // Entries that are not mirrored into the POCO, because the ConfigEntry itself is
        // the storage: they are read at human speed (UI placement, log toggles), not per
        // creature per tick.
        // -----------------------------------------------------------------------------

        /// <summary>The ServerSync locking entry. Bound first; see Init.</summary>
        public static ConfigEntry<bool> ServerConfigLocked;

        // UI positions
        /// <summary>Whether AnimalAI creatures are admitted to the registry at all. Read by
        /// <see cref="CreatureRegistry"/> during its discovery sweep.</summary>
        public static ConfigEntry<bool> DriveAnimals;

        /// <summary>Whether the stealth-metrics counters run and the server writes the BarrkBOT
        /// export file. Read by <see cref="StealthMetrics"/> and <see cref="MetricsExport"/>.</summary>
        public static ConfigEntry<bool> TelemetryExport;

        public static ConfigEntry<bool> EnableStealthUI;
        public static ConfigEntry<float> UI_EyePosX;
        public static ConfigEntry<float> UI_EyePosY;
        public static ConfigEntry<float> UI_NoisePosX;
        public static ConfigEntry<float> UI_NoisePosY;
        public static ConfigEntry<bool> UI_AllowDrag;

        // Debug
        public static ConfigEntry<bool> DebugVision;
        public static ConfigEntry<bool> DebugAI;
        public static ConfigEntry<bool> ShowPatchSaga;
        public static ConfigEntry<float> DebugLogInterval;
        public static ConfigEntry<bool> RebuildArmorData;
        public static ConfigEntry<bool> LogPerformance;

        private static bool _initialised;

        // =====================================================================
        // INITIALIZATION
        // =====================================================================

        /// <summary>
        /// Binds everything. Call once, from plugin Awake.
        ///
        /// The order below is not stylistic:
        ///   1. Migration first, so it can drop a stale key before any Bind reads it.
        ///   2. The locking entry second, because AddConfigEntry attaches a broadcast handler to
        ///      every synced entry and IsLocked is what decides whether that broadcast is allowed
        ///      to leave the machine. Registering it after the synced entries would leave a
        ///      window in which they are already broadcastable and unlocked, and would render
        ///      them editable in ConfigurationManager on first paint.
        ///   3. The synced gameplay values.
        ///   4. The local values, which are never handed to Sync at all.
        ///   5. The migration's version stamp, last, once every re-created key exists.
        /// </summary>
        public static void Init(ConfigFile file)
        {
            if (file == null || _initialised) return;
            _initialised = true;

            ConfigMigration.Begin(file);

            BindLock(file);
            BindSynced(file, Active);
            BindLocal(file);

            ConfigMigration.Complete(file);

            // LAST, and it must stay last. Everything above has now bound, so anything still
            // sitting in the file is a key no build of SoM reads - stranded by an older layout and
            // rewritten faithfully on every save since. Read PurgeOrphans' header before adding any
            // config key that is bound conditionally; it deletes exactly that.
            ConfigMigration.PurgeOrphans(file);
        }

        // =====================================================================
        // THE LOCK - the single most important entry in this file
        // =====================================================================
        private static void BindLock(ConfigFile file)
        {
            ServerConfigLocked = file.Bind("0 - General", "Lock Configuration", true,
                new ConfigDescription(
                    "ON = the server's values overwrite every client's, and only server admins may change " +
                    "them. OFF = any player may edit any synced setting and have it broadcast to everyone " +
                    "on the server. Leave this on unless you know exactly why you are turning it off."));

            try
            {
                // Not Binder.B: this entry must be registered through AddLockingConfigEntry, not
                // AddConfigEntry, and it is the one entry whose registration order matters.
                Sync.AddLockingConfigEntry(ServerConfigLocked);
            }
            catch (System.Exception ex)
            {
                // The mod still functions; what is lost is the admin gate. Say so in the words
                // that describe the consequence, because "AddLockingConfigEntry threw" tells a
                // server owner nothing about what just became possible on their server.
                ShadowsOfMidgard.Log?.LogError(
                    "[SoM] Could not install the config lock. Server admin protection is DISABLED for this " +
                    "session: any connected client is now able to broadcast its own gameplay settings to " +
                    $"every other player. Reason: {ex}");
            }
        }

        // =====================================================================
        // SERVER-SYNCED GAMEPLAY CONFIG
        // =====================================================================
        // Everything here changes what a creature perceives or how it reacts, so every peer must
        // agree on it. Section names, keys and defaults are v1's, unchanged.
        private static void BindSynced(ConfigFile file, StealthConfigModel cfg)
        {
            // ---- 1 - Systems -------------------------------------------------------------
            Binder.B(file, Sync, "1 - Systems", "EnableStealthOverride", true,
                "The master switch. ON = Shadows of Midgard computes perception for creatures. OFF = the " +
                "mod is completely inert: no patch holds an opinion, nothing is written to any creature, " +
                "and the game behaves exactly as vanilla. Turn this off to check whether a problem is SoM " +
                "without uninstalling anything.",
                v => cfg.EnableStealthOverride = v);

            Binder.B(file, Sync, "1 - Systems", "EnableVisibilitySystem", true,
                "Enable visibility calculations. OFF = light, shadow, movement, armour and weather stop " +
                "affecting how visible you are; only the other enabled senses contribute.",
                v => cfg.EnableVisibilitySystem = v);

            Binder.B(file, Sync, "1 - Systems", "EnableNoiseSystem", true,
                "Enable noise calculations. OFF = movement and armour stop generating noise, so creatures " +
                "can no longer hear you at all.",
                v => cfg.EnableNoiseSystem = v);

            Binder.B(file, Sync, "1 - Systems", "EnableHidingSystem", true,
                "Enable hiding calculations. OFF = bushes, tall grass and crouching stop granting cover.",
                v => cfg.EnableHidingSystem = v);

            Binder.B(file, Sync, "1 - Systems", "EnableCamoSystem", true,
                "Enable camouflage calculations. OFF = matching your armour to the biome stops helping.",
                v => cfg.EnableCamoSystem = v);

            // 2.1.1. Server-synced like every switch above: the peer that owns a creature is the one
            // that performs its call, so two peers disagreeing here would mean a pack that shouts
            // or stays silent depending on who owns it that second.
            Binder.B(file, Sync, "1 - Systems", "EnableCallForHelp", true,
                "Alerted creatures call their own kind for help. A Neck calls Necks; a Greydwarf calls " +
                "Greydwarfs, Brutes and Shamans. OFF = no creature ever calls for help.",
                v => cfg.EnableCallForHelp = v);

            // NOT a Binder.B with a model setter, because the registry has to read it during a
            // sweep that runs before Active is meaningful in a test harness, and because unlike
            // every entry above it changes WHICH CREATURES ARE REGISTERED rather than how a
            // registered one is scored. Turning it off mid-session does not retire the animals
            // already in the registry; they age out through the validation sweep. Server-synced,
            // because a client and a server disagreeing about which creatures SoM speaks for is
            // the kind of split-brain the digest exists to avoid.
            DriveAnimals = Binder.B(file, Sync, "1 - Systems", "DriveAnimals", true,
                "Apply the stealth model to AnimalAI creatures - deer, hares, chickens, boar piglets, " +
                "wolf cubs, lox calves and the greydwarf gem. These flee rather than fight, and until " +
                "2.0.1 they were exempt from the mod entirely, so a deer bolted from a fully hidden " +
                "player. OFF restores that older behaviour: animals get pure vanilla perception.");

            // Not a Binder.B with a model setter, like DriveAnimals above and for the same class
            // of reason: it gates whole subsystems (the counters and the export sweep) rather than
            // scoring a registered creature, and both consumers read the entry directly so it
            // works before Active is meaningful. Server-synced so one admin switch governs what
            // every peer counts - a client that kept counting after the server opted out would
            // still push blobs the server then has to know to ignore.
            TelemetryExport = Binder.B(file, Sync, "1 - Systems", "TelemetryExport", true,
                "Count per-player stealth statistics (sneak time and distance, times seen and heard, " +
                "alerts caused, engagements, undetected kills) and, on the server, write them to " +
                "config/ShadowsOfMidgard/barrkbot_stealth.json for the BarrkBOT Discord bot once a " +
                "minute. Counters reset when the server restarts. OFF stops both the counting and " +
                "the file writes; an already-written file is left in place, so delete it by hand if " +
                "you turn this off for good (a stale file that still parses reads as live data).");

            // ---- 2 - StealthBrain --------------------------------------------------------
            Binder.F(file, Sync, "2 - StealthBrain", "VisionThreshold", 0.25f, 0f, 1f,
                "Minimum visibility to be seen (0-1). Your computed visibility must EXCEED this before a " +
                "creature counts you as seen. Higher = harder to see.",
                v => cfg.VisionThreshold = v);

            Binder.F(file, Sync, "2 - StealthBrain", "HearingThreshold", 0.15f, 0f, 1f,
                "Minimum noise to be heard (0-1). Your computed noise must EXCEED this before a creature " +
                "counts you as heard. Higher = harder to hear.",
                v => cfg.HearingThreshold = v);

            Binder.F(file, Sync, "2 - StealthBrain", "SuspicionGain", 2.5f, 0f, 5f,
                "Detection gained per second while a creature can hear you but not see you clearly. " +
                "Higher = escalates to Suspicious faster.",
                v => cfg.SuspicionGain = v);

            Binder.F(file, Sync, "2 - StealthBrain", "AlertGain", 3.0f, 0f, 5f,
                "Detection gained per second while a creature sees you clearly. Higher = escalates to " +
                "Alerted and Engaged faster.",
                v => cfg.AlertGain = v);

            Binder.F(file, Sync, "2 - StealthBrain", "DetectionDecay", 0.5f, 0f, 5f,
                "Detection lost per second while a creature can neither see nor hear you. Deliberately " +
                "slower than the gains, so a momentary break in line of sight does not reset a chase.",
                v => cfg.DetectionDecay = v);

            Binder.F(file, Sync, "2 - StealthBrain", "SearchDuration", 5f, 1f, 30f,
                "Seconds a creature spends searching your last known position after losing you.",
                v => cfg.SearchDuration = v);

            Binder.F(file, Sync, "2 - StealthBrain", "GiveUpTime", 8f, 1f, 60f,
                "Seconds before a creature gives up entirely and returns to being unaware.",
                v => cfg.GiveUpTime = v);

            Binder.F(file, Sync, "2 - StealthBrain", "OtherSpeciesCallChance", 10f, 0f, 100f,
                "Percent chance that a creature of ANOTHER species within 30 m of a call for help hears the " +
                "commotion and comes too. The caller's own kind always answers. Rolled once per bystander " +
                "per minute of fighting, not once per shout. 0 = own kind only. 100 = every creature " +
                "friendly to the caller answers (how 2.1.0 behaved).",
                v => cfg.OtherSpeciesCallChance = v);

            Binder.F(file, Sync, "2 - StealthBrain", "SearchSpeedFactor", 0.5f, 0.1f, 1f,
                "Search/investigate movement speed as a fraction of the creature's own chase speed. " +
                "0.5 = half chase speed. Relative, so fast creatures still search fast.",
                v => cfg.SearchSpeedFactor = v);

            Binder.F(file, Sync, "2 - StealthBrain", "FleeSpeedFactor", 0.6f, 0.1f, 1f,
                "Movement speed of a fleeing/retreating creature as a fraction of its own run speed. " +
                "0.6 = a wounded creature runs away at 60% of its chase speed, so it can be caught. " +
                "Relative, so fast creatures still flee faster than slow ones. Bosses and boss-fight " +
                "sub-bosses never flee and are unaffected.",
                v => cfg.FleeSpeedFactor = v);

            Binder.F(file, Sync, "2 - StealthBrain", "AlertedLosRecheckInterval", 0.5f, 0.1f, 5f,
                "Seconds between line-of-sight re-checks for a creature that is ALREADY alerted. This is a " +
                "rate limit, NEVER a skip: vanilla's alerted flag suppresses only the vision cone, and the " +
                "wall-blocking check runs regardless, so an alerted creature must still lose you when you " +
                "shut a door. Raising this makes it slower to notice, never blind to it. Lower = more " +
                "responsive and more raycasts per second.",
                v => cfg.AlertedLosRecheckInterval = v);

            // ---- 3 - Visibility ----------------------------------------------------------
            Binder.F(file, Sync, "3 - Visibility", "LightPenalty", 0.35f, 0f, 2f,
                "How much the sun or moon adds to your visibility. Full daylight adds all of it, a moonlit night far less and pitch dark none; torches and fires are not counted. 0 = light does not matter.",
                v => cfg.LightPenalty = v);

            Binder.F(file, Sync, "3 - Visibility", "ShadowBonus", 0.25f, 0f, 1f,
                "How much standing in shadow subtracts from your visibility.",
                v => cfg.ShadowBonus = v);

            Binder.F(file, Sync, "3 - Visibility", "GrassBonus", 0.20f, 0f, 1f,
                "How much crouching in grass subtracts from your visibility. (The separate hiding bonus " +
                "for grass is in section 5 - this one is the visibility term.)",
                v => cfg.GrassBonus = v);

            Binder.F(file, Sync, "3 - Visibility", "MovementPenalty", 0.8f, 0f, 3f,
                "How much moving adds to your visibility, scaled by speed. 0 = running is as invisible as " +
                "standing still.",
                v => cfg.MovementPenalty = v);

            Binder.F(file, Sync, "3 - Visibility", "ArmorVisibility", 0.6f, 0f, 3f,
                "How much heavy armour adds to your visibility. 0 = plate is as stealthy as rags.",
                v => cfg.ArmorVisibility = v);

            Binder.F(file, Sync, "3 - Visibility", "WeatherVisReduction", 0.20f, 0f, 1f,
                "How much rain or snow subtracts from your visibility.",
                v => cfg.WeatherVisReduction = v);

            Binder.F(file, Sync, "3 - Visibility", "FogVisReduction", 0.30f, 0f, 1f,
                "How much fog subtracts from your visibility.",
                v => cfg.FogVisReduction = v);

            // ---- 4 - Noise ---------------------------------------------------------------
            Binder.F(file, Sync, "4 - Noise", "MovementNoise", 0.7f, 0f, 3f,
                "How much noise moving generates, scaled by speed.",
                v => cfg.MovementNoise = v);

            Binder.F(file, Sync, "4 - Noise", "ArmorNoise", 0.6f, 0f, 3f,
                "How much noise heavy armour generates.",
                v => cfg.ArmorNoise = v);

            Binder.F(file, Sync, "4 - Noise", "CrouchNoiseReduction", 0.6f, 0f, 1f,
                "Fraction of your noise removed while crouching. 1.0 = crouching is silent.",
                v => cfg.CrouchNoiseReduction = v);

            Binder.F(file, Sync, "4 - Noise", "WeatherNoiseReduction", 0.4f, 0f, 1f,
                "Fraction of your noise masked by rain, snow or mist.",
                v => cfg.WeatherNoiseReduction = v);

            // ---- 5 - Hiding --------------------------------------------------------------
            Binder.F(file, Sync, "5 - Hiding", "BushBonus", 0.4f, 0f, 1f,
                "Cover granted by standing inside a bush.",
                v => cfg.BushBonus = v);

            // Same key name as "3 - Visibility"/GrassBonus, deliberately: they are different
            // terms in different formulas and both are v1 names, so both are frozen. BepInEx and
            // ServerSync both key on section+key, so the two never collide.
            Binder.F(file, Sync, "5 - Hiding", "GrassBonus", 0.25f, 0f, 1f,
                "Cover granted by crouching in tall grass.",
                v => cfg.GrassBonus_Hiding = v);

            Binder.F(file, Sync, "5 - Hiding", "CrouchBonus", 0.15f, 0f, 1f,
                "Cover granted by crouching, anywhere.",
                v => cfg.CrouchBonus = v);

            // ---- 6 - Camo ----------------------------------------------------------------
            Binder.F(file, Sync, "6 - Camo", "BiomeCamo", 0.15f, 0f, 1f,
                "Concealment granted while your gear matches the biome you are standing in.",
                v => cfg.BiomeCamo = v);

            Binder.F(file, Sync, "6 - Camo", "ArmorCamo", 0.10f, 0f, 1f,
                "Concealment granted by camouflaging armour (ghillie, forest, swamp and similar).",
                v => cfg.ArmorCamo = v);

            // ---- 7 - Awareness -----------------------------------------------------------
            Binder.F(file, Sync, "7 - Awareness", "SuspiciousThreshold", 0.15f, 0f, 1f,
                "Detection level at which a creature becomes Suspicious - it knows something is there.",
                v => cfg.SuspiciousThreshold = v);

            Binder.F(file, Sync, "7 - Awareness", "AlertedThreshold", 0.40f, 0f, 1f,
                "Detection level at which a creature becomes Alerted - it is actively looking for you. " +
                "Should sit above SuspiciousThreshold.",
                v => cfg.AlertedThreshold = v);

            Binder.F(file, Sync, "7 - Awareness", "EngagedThreshold", 0.75f, 0f, 1f,
                "Detection level at which a creature becomes Engaged - it has you and is committing. " +
                "Should sit above AlertedThreshold.",
                v => cfg.EngagedThreshold = v);

            // ---- 8 - Detection Ranges ----------------------------------------------------
            Binder.F(file, Sync, "8 - Detection Ranges", "MaxVisualRange", 40f, 5f, 100f,
                "Maximum distance in metres at which a creature can see you at all.",
                v => cfg.MaxVisualRange = v);

            Binder.F(file, Sync, "8 - Detection Ranges", "MaxHearingRange", 25f, 5f, 80f,
                "Maximum distance in metres at which a creature can hear you at all.",
                v => cfg.MaxHearingRange = v);

            Binder.F(file, Sync, "8 - Detection Ranges", "VisionConeHalfAngle", 60f, 15f, 180f,
                "HALF the creature's field of view, in degrees, until it has been alerted to you. 60 = a " +
                "120 degree cone. Once a creature is alerted to you it sees all round, as vanilla creatures " +
                "do. Only affects sight; hearing is omnidirectional. 180 = no blind spot behind it at all.",
                v => cfg.VisionConeHalfAngle = v);

            Binder.F(file, Sync, "8 - Detection Ranges", "CloseQuartersRange", 4f, 0f, 10f,
                "Once a creature is fighting you, it sees you within this many metres of its body whatever " +
                "the light, cover or camouflage, so fights in the dark do not go quiet. Walls, doors and mist " +
                "still block it, and it never sees you where a vanilla creature could not. Get further away " +
                "than this, or out of its sight, to break off. 0 = off.",
                v => cfg.CloseQuartersRange = v);

            Binder.I(file, Sync, "8 - Detection Ranges", "MaxTrackedPlayersPerCreature", 10, 1, 64,
                "How many players one creature remembers at once. Each tracked player costs a little CPU " +
                "and a little network per creature, so this is the main cost lever on a busy server - but " +
                "it is synced, not local, because dropping a track changes what the creature perceives and " +
                "the owning client simulates.",
                v => cfg.MaxTrackedPlayersPerCreature = v);

            // ---- 10 - Sneak Speed (2.1.0) ------------------------------------------------
            // Server-synced: movement speed is gameplay, and a client must not set its own.
            Binder.B(file, Sync, "10 - Sneak Speed", "SkillScaledSneakSpeed", true,
                "Sneak faster as your Sneak skill rises, like the SNEAKer mod: at level 0 you sneak at the " +
                "normal speed, at level 100 you sneak MaxSneakSpeedBonus faster, and in between it rises evenly. " +
                "No bonus while over-encumbered. OFF = vanilla sneak speed.",
                v => cfg.SkillSneakSpeed = v);

            Binder.F(file, Sync, "10 - Sneak Speed", "MaxSneakSpeedBonus", 3f, 0f, 5f,
                "Extra sneak speed at Sneak level 100, in metres per second, added to the game's own sneak " +
                "speed. 3 is SNEAKer's default. Moving faster also makes more noise, so a quick sneak is a " +
                "louder one.",
                v => cfg.SneakSpeedBonusAtMax = v);

            Binder.B(file, Sync, "10 - Sneak Speed", "StepAsideForSNEAKer", true,
                "When the SNEAKer mod is also installed, let SNEAKer handle sneak speed and add nothing here, " +
                "so the bonus is never counted twice. OFF = both bonuses add up.",
                v => cfg.StepAsideForSneaker = v);
        }

        // =====================================================================
        // CLIENT-LOCAL CONFIG
        // =====================================================================
        // Deliberately never handed to Sync - the null in every Binder call below is the
        // explicit declaration of that. Where a HUD widget sits on YOUR screen and how noisy
        // YOUR log is are not the server's business, and syncing them would drag every player's
        // widgets around whenever one person moved theirs.
        private static void BindLocal(ConfigFile file)
        {
            EnableStealthUI = Binder.B(file, null, "UI", "EnableStealthUI", true,
                "Show the stealth gem and noise meter.");

            // Range is generous rather than screen-sized on purpose: these are saved drag
            // positions, and a user on a 5120-wide display must be able to put a widget at the
            // edge. The bound only exists to stop a corrupt value stranding a widget in
            // unreachable space.
            UI_EyePosX = Binder.F(file, null, "UI", "EyePosX", 80f, -4000f, 4000f,
                "Saved horizontal position of the stealth gem. Updated automatically when you drag it.");

            UI_EyePosY = Binder.F(file, null, "UI", "EyePosY", 80f, -4000f, 4000f,
                "Saved vertical position of the stealth gem. Updated automatically when you drag it.");

            UI_NoisePosX = Binder.F(file, null, "UI", "NoisePosX", 80f, -4000f, 4000f,
                "Saved horizontal position of the noise meter. Updated automatically when you drag it.");

            UI_NoisePosY = Binder.F(file, null, "UI", "NoisePosY", 40f, -4000f, 4000f,
                "Saved vertical position of the noise meter. Updated automatically when you drag it.");

            // ON BY DEFAULT SINCE SCHEMA v4. It shipped off in 2.0.1 because dragging was then
            // raycast-driven and a raycast target eats the click it catches - and the immediate
            // report was that the eye and bar were "stuck", because off meant the widgets never
            // accepted pointer input at all. Dragging is now POLLED (StealthGem.PollDrag - pointer
            // events reach the HUD canvas only under some menus, so the raycast route worked in
            // the pause menu and died elsewhere), the widgets are never raycast targets and
            // cannot intercept a click under any setting. The switch survives purely as a
            // position lock.
            UI_AllowDrag = Binder.B(file, null, "UI", "AllowDrag", true,
                "Let the gem and the meter be dragged with the mouse while a menu is open (the only " +
                "time the game frees the cursor). Turn off to lock them in place. The widgets never " +
                "block or swallow mouse clicks either way, and the four position values above can " +
                "always be edited by hand.");

            DebugVision = Binder.B(file, null, "9 - Debug", "EnableVisionDebug", false,
                "Verbose logging of the visibility and noise terms computed for your own character.");

            DebugAI = Binder.B(file, null, "9 - Debug", "EnableAIDebug", false,
                "Verbose logging of creature state transitions and the decisions behind them.");

            // DEFAULT FLIPPED TO OFF IN SCHEMA v3, AND THE MEANING WIDENED. It used to mean "log
            // the patch list" and defaulted on; it now forces BOTH full startup tables - the
            // capability probe's twenty-five rows and the patch roll call. Off, because on a
            // healthy launch those thirty-five lines say nothing the two summary lines do not, and
            // the capability table's impact column (Fatal/FeatureOff on rows that PASSED) reads as
            // a wall of failures to anyone who has not memorised which column is which.
            //
            // Nothing is hidden by this. A capability failure prints the whole table plus a line
            // per failing row at its own severity, and a patch failure prints the whole roll call
            // plus an error per failure - both regardless of this switch. It only quietens success.
            ShowPatchSaga = Binder.B(file, null, "9 - Debug", "ShowPatchSaga", false,
                "Print the full startup tables even when everything worked: every vanilla member the " +
                "mod resolved, and every Harmony patch it applied. Off by default because a healthy " +
                "launch reports both in one line each. Turn it on when a game update might have moved " +
                "a method out from under the mod and you want to see the whole set. FAILURES ARE " +
                "ALWAYS REPORTED IN FULL whatever this is set to.");

            DebugLogInterval = Binder.F(file, null, "9 - Debug", "DebugLogInterval", 1.0f, 0f, 60f,
                "Minimum seconds between repeated debug lines about the same creature. State changes are " +
                "always logged regardless. 0 = unthrottled, which at 20 Hz per creature will bury the log.");

            RebuildArmorData = Binder.B(file, null, "9 - Debug", "RebuildArmorData", false,
                "One-shot repair switch. ON = re-derive every armour entry from scratch on the next " +
                "launch, then turn itself back off. Your existing armour data file is backed up alongside " +
                "itself with a .bak extension first, and ANY hand edits in it are overwritten. Use this " +
                "when a piece of armour is scored wrongly, or after installing an armour mod.");

            LogPerformance = Binder.B(file, null, "9 - Debug", "LogPerformance", false,
                "Periodically log how long the evaluation sweep took, how many creatures it covered and " +
                "whether the frame budget was exhausted. Leave off unless you are chasing a stutter.");
        }
    }
}
