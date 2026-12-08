namespace ShadowsOfMidgard
{
    /// <summary>
    /// The live config snapshot. Plain fields, no properties, no ConfigEntry indirection.
    ///
    /// WHY A POCO AND NOT ConfigEntry.Value EVERYWHERE. Every read of ConfigEntry&lt;T&gt;.Value
    /// is a virtual property call on a class that also owns a lock and an event; the sensing
    /// and brain paths read a dozen of these per creature per evaluation, at 20 Hz, for every
    /// loaded creature. Binder pushes the value into this object once at bind time and once
    /// per SettingChanged, so the hot paths only ever touch a field load.
    ///
    /// Field names, defaults and the tuning comments below are carried over verbatim from
    /// v1.9 <c>Config/StealthConfigModel.cs</c>. The four sensing formulas are ported term for
    /// term (plan WP-4), so changing a default here silently changes behaviour that the
    /// evaluator parity harness is asserting against. Change defaults deliberately, not while
    /// tidying.
    /// </summary>
    public class StealthConfigModel
    {
        // ============================================================
        // MASTER SWITCH
        // ============================================================

        // The one switch that makes SoM inert. OFF = every patch prefix returns "no opinion",
        // nothing is written to any ZDO, and the game behaves exactly as vanilla.
        //
        // This field is only the STORED value. Runtime.Active is the authority the patch layer
        // reads, and it must be computed as (world up && registry initialised && this flag) by
        // whoever owns the scheduler - see SOMConfig.StealthOverrideEnabled. Two writers of
        // Runtime.Active would fight every frame, so config does not write it directly.
        public bool EnableStealthOverride = true;

        // ============================================================
        // CALLS FOR HELP (2.1.1)
        // ============================================================

        // OFF = no creature ever calls for help: no census is taken, no call is raised, none is
        // performed. Everything else in the mod is untouched.
        public bool EnableCallForHelp = true;

        // Chance, in PERCENT (0-100), that a creature of ANOTHER species within earshot of a call
        // comes too. The caller's own family always answers. Rolled once per bystander per minute
        // of commotion (AllyCall.NoiseWindow), not once per shout. 0 = family only; 100 = every
        // creature friendly to the caller answers, which is how 2.1.0 behaved.
        public float OtherSpeciesCallChance = 10f;

        // ============================================================
        // STEALTH BRAIN SETTINGS - Core Detection & Response
        // ============================================================

        // Visibility must exceed this to count as "seen"
        // HARDER TO SEE: 0.12 → 0.25 (player must be more visible)
        public float VisionThreshold = 0.25f;

        // Noise must exceed this to count as "heard"
        // HARDER TO HEAR: 0.08 → 0.15 (player must be louder)
        public float HearingThreshold = 0.15f;

        // Suspicion gain when partially detected (hearing or weak vision)
        // INCREASED: 1.2 → 2.5 (faster escalation when hearing player)
        public float SuspicionGain = 2.5f;

        // Alert gain when clearly detected (strong vision)
        // INCREASED: 1.2 → 3.0 (much faster when seeing clearly)
        public float AlertGain = 3.0f;

        // Detection decay when not seen or heard
        // Slower decay allows states to persist during brief LOS breaks
        public float DetectionDecay = 0.5f;

        // How long AI searches after losing sight
        // GIVE UP SOONER: 8 → 4 (shorter search duration)
        public float SearchDuration = 5f;

        // How long until AI gives up entirely
        // LOSE ENGAGED FASTER: 15 → 8 (faster to reset from Engaged)
        public float GiveUpTime = 8f;

        // Movement speed while searching/investigating, as a fraction of the creature's
        // own chase (run) speed. 0.5 = half chase speed.
        public float SearchSpeedFactor = 0.5f;

        // Movement speed while fleeing/retreating, as a fraction of the creature's own
        // run speed. Applied the same way as SearchSpeedFactor - the Character.SetMoveDir
        // prefix scales the move-direction magnitude, which for a non-player IS the
        // throttle (Character.UpdateWalking L8196-8199 renormalises for players only).
        // Bosses and BWH sub-bosses never flee at all (FleeEvaluator gates them out), so
        // this knob cannot touch them.
        public float FleeSpeedFactor = 0.6f;

        // Seconds between line-of-sight re-casts for a track that is ALREADY Alerted.
        //
        // This is a rate limit, never a skip. Vanilla's `alerted` argument gates only the
        // field-of-view cone (assembly_valheim CanSeeTarget L4608); the view-block raycast at
        // L4614 and the mist check at L4618 run regardless of alertness. Two of the three v2
        // design proposals skipped the cast once a track reached Alerted, which latches the
        // creature into seeing through walls forever - detection stays pinned at maximum,
        // which keeps the state at Alerted, which keeps the cast skipped. Raising this value
        // makes an alerted creature slower to notice that you shut the door behind you; it
        // never makes it blind to the fact.
        public float AlertedLosRecheckInterval = 0.5f;


        // ============================================================
        // VISIBILITY SETTINGS - Light-based detection
        // ============================================================

        // Visibility added by the sun or moon: all of it in full daylight, far less by moonlight
        // (brightness = intensity x colour grey, see VisibilitySystem.SunBrightness)
        public float LightPenalty = 0.35f;

        // Visibility reduction when in shadow
        public float ShadowBonus = 0.25f;

        // Visibility reduction when inside grass
        public float GrassBonus = 0.20f;

        // Visibility increase from movement speed
        public float MovementPenalty = 0.8f;

        // Visibility increase from armor (heavier = more visible)
        public float ArmorVisibility = 0.6f;

        // Visibility reduction during rain/snow
        public float WeatherVisReduction = 0.20f;

        // Visibility reduction from fog/mist
        public float FogVisReduction = 0.30f;


        // ============================================================
        // NOISE SETTINGS - Sound-based detection
        // ============================================================

        // Noise generated from movement speed
        public float MovementNoise = 0.7f;

        // Noise generated from armor (heavier = louder)
        public float ArmorNoise = 0.6f;

        // Noise reduction when crouching
        public float CrouchNoiseReduction = 0.6f;

        // Noise reduction during rain/snow/mist
        public float WeatherNoiseReduction = 0.4f;


        // ============================================================
        // HIDING SETTINGS - Environmental cover
        // ============================================================

        // Hiding bonus when inside bushes
        public float BushBonus = 0.4f;

        // Hiding bonus when inside tall grass
        public float GrassBonus_Hiding = 0.25f;

        // Hiding bonus when crouching
        public float CrouchBonus = 0.15f;


        // ============================================================
        // CAMO SETTINGS - Armor/Biome blending
        // ============================================================

        // General biome camouflage bonus (applies in matching biome)
        public float BiomeCamo = 0.15f;

        // Camouflage bonus from armor (ghillie, forest, swamp, etc.)
        public float ArmorCamo = 0.10f;


        // ============================================================
        // AWARENESS THRESHOLDS - State transitions
        // ============================================================

        // Detection level → Suspicious
        public float SuspiciousThreshold = 0.15f;

        // Detection level → Alerted
        public float AlertedThreshold = 0.40f;

        // Detection level → Engaged
        public float EngagedThreshold = 0.75f;

        // ============================================================
        // DETECTION RANGE & FOV - Distance and angle limits
        // ============================================================

        // Maximum visual detection range (meters). Beyond this, AI cannot see the player.
        public float MaxVisualRange = 40f;

        // Maximum hearing detection range (meters). Beyond this, AI cannot hear the player.
        public float MaxHearingRange = 25f;

        // AI vision cone half-angle (degrees). 60 = 120° total field of view.
        // Only affects visual detection — hearing is omnidirectional. Applies only until the
        // creature is alerted to that player; after that it sees all round, as vanilla does.
        public float VisionConeHalfAngle = 60f;

        // Metres from a creature's body within which, once it is ENGAGED with a player, it sees
        // that player whatever the light, cover or camouflage. Line of sight is still required,
        // and it never sees beyond vanilla's own reach (Perception.CloseQuartersSight). 0 = off.
        public float CloseQuartersRange = 4f;

        // How many players one creature keeps a per-player track for.
        //
        // v1 kept a single scalar awareness state per creature, which is why the HUD lit up for
        // a sneaking player whenever the creature was fighting somebody else. v2 keeps one track
        // per nearby player, so this is the per-creature ceiling. It is server-synced because
        // eviction changes what a creature perceives, and the owning client simulates - two
        // peers with different caps would drive the same creature differently.
        public int MaxTrackedPlayersPerCreature = 10;

        // ============================================================
        // SNEAK SPEED (2.1.0) - see Patches/P_Character_UpdateWalking.cs
        // ============================================================
        // Sneak speed rises with the Sneak skill: + SneakSpeedBonusAtMax m/s at level 100, linear
        // in between. Defaults match SNEAKer's, so swapping one for the other changes nothing.
        public bool SkillSneakSpeed = true;
        public float SneakSpeedBonusAtMax = 3f;
        // SNEAKer installed: SoM adds nothing, so the bonus is never counted twice.
        public bool StepAsideForSneaker = true;

        // ============================================================
        // SYSTEM ENABLE TOGGLES
        // ============================================================
        public bool EnableVisibilitySystem = true;
        public bool EnableNoiseSystem = true;
        public bool EnableHidingSystem = true;
        public bool EnableCamoSystem = true;

    }
}
