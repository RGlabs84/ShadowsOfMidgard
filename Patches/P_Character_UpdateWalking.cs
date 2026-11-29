using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Transpiler on <c>Character.UpdateWalking(float)</c> (2.1.0): the local player sneaks faster as
    /// their Sneak skill rises, the way SNEAKer (blacks7ar) does it, at the same default (+3 m/s at
    /// level 100).
    ///
    /// =====================================================================================
    /// WHERE THE BONUS GOES (1.0.31, unchanged since 1.0.21)
    /// =====================================================================================
    /// UpdateWalking picks ONE base speed into a local:
    ///   walk = m_walkSpeed   run = m_runSpeed * GetRunSpeedFactor()   jog = m_speed * GetJogSpeedFactor()
    ///   else if (crouching || IsEncumbered()) speed = m_crouchSpeed;
    /// SoM inserts <c>ldarg.0; call SneakSpeed.Apply(float, Character)</c> right before the store of
    /// that last branch, so the bonus is ADDED to whatever value is about to be stored. Nothing is
    /// written to any field.
    ///
    /// The store is found BY PLACE, not by the <c>ldfld m_crouchSpeed</c>: the first stloc after the
    /// first IsEncumbered() call, into the same local the jog speed goes into. That is what still
    /// works when another mod has already rewritten the load: SNEAKer replaces <c>ldfld m_crouchSpeed</c>
    /// with its own call, and ThunderFeet 0.1.2 inserts its own call before the same store. All three
    /// can be installed together in any patch order, and every one of them adds rather than replaces.
    ///
    /// =====================================================================================
    /// SNEAKER INSTALLED: SoM STEPS ASIDE (default)
    /// =====================================================================================
    /// With SNEAKer loaded, its own Enable Mod on, and <c>StepAsideForSNEAKer</c> on, SoM adds nothing, so a
    /// player never gets the bonus twice; with SNEAKer switched off in its config, SoM gives the bonus. The check is made on first use rather than in Awake, because the chainloader
    /// may load SNEAKer after SoM.
    ///
    /// Bonus only while crouching and not encumbered (encumbered walking uses the same branch and
    /// the same field), only for <c>Player.m_localPlayer</c> (the only player this peer simulates),
    /// so a dedicated server never runs it. The hook sits inside the sneak branch only, so it costs
    /// nothing while jogging, running or standing still.
    /// </summary>
    [HarmonyPatch(typeof(Character), "UpdateWalking")]
    internal static class P_Character_UpdateWalking
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> code = instructions.ToList();
            if (SneakSpeed.Attach(code, out string why))
                ShadowsOfMidgard.Log?.LogInfo("[SoM/Sneak] skill-scaled sneak speed attached to the walking code");
            else
                ShadowsOfMidgard.Log?.LogWarning(
                    $"[SoM/Sneak] the walking code is not what SoM expects ({why}). Sneaking runs at " +
                    "vanilla speed; nothing else is affected.");
            return code;
        }
    }

    public static class SneakSpeed
    {
        public const string SneakerGuid = "blacks7ar.SNEAKer";

        // 0 = not checked yet, 1 = SNEAKer loaded, 2 = not loaded.
        private static int _sneaker;

        // SNEAKer's own "2- General / Enable Mod" switch (a Toggle enum, On/Off). Read once and again on every
        // change to its config file (ServerSync's pushes raise SettingChanged too), so the hot path reads a bool.
        private static ConfigFile _sneakerConfig;
        private static ConfigEntryBase _sneakerEnable;
        private static bool _sneakerOn = true;

        /// <summary>True when SNEAKer is loaded. Checked once, on first use, and logged once.</summary>
        public static bool SneakerPresent
        {
            get
            {
                if (_sneaker == 0)
                {
                    bool present = Chainloader.PluginInfos != null && Chainloader.PluginInfos.ContainsKey(SneakerGuid);
                    _sneaker = present ? 1 : 2;
                    if (present)
                    {
                        HookSneakerSwitch();
                        ShadowsOfMidgard.Log?.LogInfo(SOMConfig.Active.StepAsideForSneaker
                            ? "[SoM/Sneak] SNEAKer is installed: while its Enable Mod is on, SoM adds no sneak bonus of its own (StepAsideForSNEAKer = on)."
                            : "[SoM/Sneak] SNEAKer is installed and StepAsideForSNEAKer is off: both sneak bonuses add up.");
                    }
                }
                return _sneaker == 1;
            }
        }

        /// <summary>SNEAKer is loaded AND its own Enable Mod is on. An unreadable switch counts as on, so SoM
        /// steps aside: a missing bonus is the safe mistake, a doubled one is not.</summary>
        public static bool SneakerActive => SneakerPresent && _sneakerOn;

        private static void HookSneakerSwitch()
        {
            try
            {
                BaseUnityPlugin plugin = Chainloader.PluginInfos.TryGetValue(SneakerGuid, out PluginInfo info) ? info?.Instance : null;
                ConfigFile cfg = plugin != null ? plugin.Config : null;
                if (cfg == null) return;
                foreach (ConfigDefinition def in cfg.Keys)
                {
                    if (def.Key == "Enable Mod") { _sneakerEnable = cfg[def]; break; }
                }
                if (_sneakerEnable == null) return;
                _sneakerConfig = cfg;
                _sneakerConfig.SettingChanged += OnSneakerSettingChanged;
                ReadSneakerSwitch();
            }
            catch (System.Exception ex)
            {
                ShadowsOfMidgard.Log?.LogWarning($"[SoM/Sneak] could not read SNEAKer's Enable Mod; treating it as on. {ex.GetType().Name}: {ex.Message}");
            }
        }

        private static void OnSneakerSettingChanged(object sender, SettingChangedEventArgs e)
        {
            if (e != null && ReferenceEquals(e.ChangedSetting, _sneakerEnable)) ReadSneakerSwitch();
        }

        private static void ReadSneakerSwitch()
        {
            object v = _sneakerEnable?.BoxedValue;
            _sneakerOn = v == null || !string.Equals(v.ToString(), "Off", System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The bonus SoM would add for this character right now, in m/s. Zero for anyone but the local
        /// player, when switched off, when SNEAKer is handling it, and when encumbered.
        /// </summary>
        public static float Bonus(Character character)
        {
            if (!ReferenceEquals(character, Player.m_localPlayer) || character == null) return 0f;
            StealthConfigModel cfg = SOMConfig.Active;
            if (!cfg.SkillSneakSpeed || cfg.SneakSpeedBonusAtMax <= 0f) return 0f;
            if (cfg.StepAsideForSneaker && SneakerActive) return 0f;
            // This branch is "crouching OR encumbered"; not encumbered therefore means crouching.
            if (character.IsEncumbered()) return 0f;
            float factor = character.GetSkillFactor(Skills.SkillType.Sneak);
            if (float.IsNaN(factor) || factor <= 0f) return 0f;
            if (factor > 1f) factor = 1f;
            return cfg.SneakSpeedBonusAtMax * factor;
        }

        /// <summary>Called from the walking code with the sneak speed about to be stored.</summary>
        public static float Apply(float speed, Character character)
        {
            try { return speed + Bonus(character); }
            catch (System.Exception ex)
            {
                Runtime.ReportFault("SneakSpeed.Apply", ex);
                return speed;
            }
        }

        /// <summary>Teardown only: re-check SNEAKer on the next use.</summary>
        public static void Clear()
        {
            if (_sneakerConfig != null) _sneakerConfig.SettingChanged -= OnSneakerSettingChanged;
            _sneakerConfig = null;
            _sneakerEnable = null;
            _sneakerOn = true;
            _sneaker = 0;
        }

        /// <summary>
        /// Inserts the call, or changes nothing and says why. Public so an offline harness can run it
        /// against the real method body.
        /// </summary>
        public static bool Attach(List<CodeInstruction> code, out string why)
        {
            MethodInfo encumbered = AccessTools.Method(typeof(Character), nameof(Character.IsEncumbered));
            FieldInfo jogField = AccessTools.Field(typeof(Character), "m_speed");
            MethodInfo apply = AccessTools.Method(typeof(SneakSpeed), nameof(Apply));
            if (encumbered == null || jogField == null || apply == null)
            {
                why = "IsEncumbered, m_speed or the hook could not be resolved";
                return false;
            }

            int jogLoads = code.Count(c => c.LoadsField(jogField));
            if (jogLoads != 1)
            {
                why = $"m_speed is read {jogLoads} times, expected 1";
                return false;
            }
            int jog = code.FindIndex(c => c.LoadsField(jogField));
            int jogStore = code.FindIndex(jog, c => c.IsStloc());

            int test = code.FindIndex(c => c.Calls(encumbered));
            int sneak = test < 0 ? -1 : code.FindIndex(test, c => c.IsStloc());
            // Vanilla: call IsEncumbered, brfalse, ldarg.0, ldfld m_crouchSpeed, stloc (4 apart).
            // Slack for other mods' inserted calls (ThunderFeet and SoM add two instructions each).
            if (test < 0 || sneak < 0 || sneak - test > 12)
            {
                why = "no sneak speed store after the IsEncumbered test";
                return false;
            }
            if (jogStore < 0 || code[jogStore].opcode != code[sneak].opcode ||
                !Equals(code[jogStore].operand, code[sneak].operand))
            {
                why = "the sneak and jog speeds are not stored in the same local";
                return false;
            }

            // Inserted before the store; labels stay on the instructions that carry them, and nothing
            // jumps between a load and its store.
            code.InsertRange(sneak, new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, apply),
            });
            why = null;
            return true;
        }
    }
}
