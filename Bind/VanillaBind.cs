using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// What SoM loses if one capability fails to bind. Each row of the capability table declares
    /// exactly one of these, and the value is the worst case for THAT row failing on its own -
    /// where a fallback rung exists, the row is rated as if the rung will be taken.
    /// </summary>
    public enum BindImpact
    {
        /// <summary>The patch layer does not install and <see cref="Runtime.Degrade"/> is tripped.</summary>
        Fatal,

        /// <summary>One SoM feature switches off. The perception model is unaffected.</summary>
        FeatureOff,

        /// <summary>One term of the perception model falls back to a value that cannot perceive
        /// more than vanilla. SoM keeps running.</summary>
        TermDegraded,

        /// <summary>Nothing switches off. The member is probed as a canary: SoM does not call it,
        /// but its disappearance means an assumption SoM's design rests on has changed.</summary>
        Advisory
    }

    /// <summary>One vanilla member SoM depends on, whether it resolved, and what happens if not.</summary>
    public sealed class VanillaCapability
    {
        public string Name { get; }
        public BindImpact Impact { get; }
        public string Consequence { get; }

        /// <summary>True once the member has been found on the running build with the shape SoM
        /// compiled against.</summary>
        public bool Ok { get; internal set; }

        /// <summary>Why it failed, or where it was actually found when that is not where SoM
        /// expected it.</summary>
        public string Detail { get; internal set; }

        internal VanillaCapability(string name, BindImpact impact, string consequence)
        {
            Name = name;
            Impact = impact;
            Consequence = consequence;
            Ok = false;
            Detail = "not probed";
        }
    }

    /// <summary>
    /// The capability model: goal #1 of the v2 overhaul, "prepare for Valheim v1.0 without
    /// breaking current Valheim".
    ///
    /// WHAT A CAPABILITY IS NOT. It is not a reflection delegate. SoM compiles against
    /// assembly_publicizer.dll, which IS assembly_valheim with every private, protected and
    /// internal member made public, so <c>monsterAI.m_targetCreature</c> and
    /// <c>baseAI.SetAlerted(true)</c> are plain C# - no AccessTools, no FieldRef, no delegate
    /// creation, nothing to get wrong at the call site. v1 reflected anyway and paid for it:
    /// <c>FieldRefAccess&lt;BaseAI, Character&gt;("m_targetCreature")</c> named BaseAI as the
    /// declaring type when the field is declared on MonsterAI (facts §1.5), threw
    /// MissingFieldException into a swallowing catch, and left ally-calling silently inert for the
    /// whole of v1. Reflection did not make that binding safer; it made the failure invisible.
    ///
    /// WHAT A CAPABILITY IS. A startup PROBE that the member still exists on the running build
    /// with the shape SoM compiled against - right name, right declaring type, right parameter
    /// list, right return/field type, right static-ness. Direct calls stay direct calls. The probe
    /// only decides two things: whether the patch layer installs at all, and whether
    /// <see cref="Runtime.Degrade"/> is tripped. The value of that is timing: a future build that
    /// renames a member produces ONE log line at startup and a clean fall-back to vanilla, instead
    /// of a MissingMethodException surfacing from inside <c>FindEnemy</c> on the twentieth minute
    /// of a raid, at 20 Hz, per creature.
    ///
    /// WHY THE TABLE IS SHORT. A capability row is a maintenance liability - the plan warns that a
    /// long prose-verified table is itself a risk. Every row below is a member SoM v2 genuinely
    /// touches, plus four deliberate canaries that are marked <see cref="BindImpact.Advisory"/> and
    /// switch nothing off. Nothing is listed "for completeness".
    /// </summary>
    public static class VanillaBind
    {
        // ===================================================================================
        // CAPABILITY NAMES. Use the constants, never the literals - these strings are also the
        // display names in the log table, so they are written as signatures on purpose.
        // ===================================================================================

        // --- the sense group. Atomic: all six or none (facts §2.7, cross-cutting rule 3) ---
        public const string BaseAI_CanSenseTarget_Instance = "BaseAI.CanSenseTarget(Character)";
        public const string BaseAI_CanSeeTarget_Instance = "BaseAI.CanSeeTarget(Character)";
        public const string BaseAI_CanHearTarget_Instance = "BaseAI.CanHearTarget(Character)";
        public const string BaseAI_CanSenseTarget_Static = "BaseAI.CanSenseTarget(Transform,Vector3,float,float,float,bool,bool,Character,bool,bool) [static]";
        public const string BaseAI_CanSeeTarget_Static = "BaseAI.CanSeeTarget(Transform,Vector3,float,float,bool,bool,Character) [static]";
        public const string BaseAI_CanHearTarget_Static = "BaseAI.CanHearTarget(Transform,float,Character) [static]";

        // --- the alert group ---
        public const string BaseAI_Alert = "BaseAI.Alert()";
        public const string BaseAI_SetAlerted = "BaseAI.SetAlerted(bool)";
        public const string BaseAI_IsAlerted = "BaseAI.IsAlerted()";

        // --- line-of-sight geometry: the mask and the two endpoints ---
        public const string BaseAI_ViewBlockMask = "BaseAI.m_viewBlockMask [static field]";
        public const string Character_Eye = "Character.m_eye [field]";
        public const string Character_IsCrouching = "Character.IsCrouching()";
        public const string Character_GetCenterPoint = "Character.GetCenterPoint()";

        // --- the mist gate ---
        public const string ParticleMist_IsMistBlocked = "ParticleMist.IsMistBlocked(Vector3,Vector3) [static]";
        public const string BaseAI_MistVision = "BaseAI.m_mistVision [field]";

        // --- creature roster (two rungs) ---
        public const string BaseAI_BaseAIInstances = "BaseAI.BaseAIInstances [static property]";
        public const string BaseAI_GetAllInstances = "BaseAI.GetAllInstances() [static]";

        // --- target read / write ---
        public const string MonsterAI_GetTargetCreature = "MonsterAI.GetTargetCreature()";
        public const string MonsterAI_TargetCreature = "MonsterAI.m_targetCreature [field]";

        // --- the animal half ---
        public const string AnimalAI_Target = "AnimalAI.m_target [field]";
        public const string AnimalAI_UpdateAI = "AnimalAI.UpdateAI(float)";

        // --- damage hook ---
        public const string Character_OnDamagedDelegate = "Character.m_onDamaged [field]";

        // --- skill-scaled sneak speed (2.1.0) ---
        public const string Character_UpdateWalking = "Character.UpdateWalking(float)";
        public const string Character_IsEncumbered = "Character.IsEncumbered()";
        public const string Character_GetSkillFactor = "Character.GetSkillFactor(SkillType)";
        public const string Character_CrouchSpeed = "Character.m_crouchSpeed [field]";

        // --- player identity and roster ---
        public const string Player_GetPlayerID = "Player.GetPlayerID()";
        public const string Player_GetAllPlayers = "Player.GetAllPlayers() [static]";
        public const string ZNet_GetAllCharacterZDOS = "ZNet.GetAllCharacterZDOS()";

        // --- canaries: SoM neither calls nor patches these ---
        public const string MonsterAI_UpdateTarget = "MonsterAI.UpdateTarget(Humanoid,float,out bool,out bool)";
        public const string BaseAI_FindEnemy = "BaseAI.FindEnemy()";

        // ===================================================================================
        // TABLE
        // ===================================================================================

        private static readonly List<VanillaCapability> _caps = new List<VanillaCapability>(32);
        private static readonly Dictionary<string, VanillaCapability> _byName =
            new Dictionary<string, VanillaCapability>(32, StringComparer.Ordinal);

        private static string _report = "[SoM/VanillaBind] not probed yet.";

        /// <summary>True once <see cref="Probe"/> has run. Set before any probing happens, so a
        /// catastrophic failure inside the probe cannot cause re-entry and a second log flood.</summary>
        public static bool Probed { get; private set; }

        /// <summary>The capability table, in probe order. Exposed so a sibling mod can feature-detect
        /// what SoM actually managed to bind rather than merely that SoM is loaded.</summary>
        public static IList<VanillaCapability> Capabilities => _caps.AsReadOnly();

        /// <summary>Number of rows that failed to bind.</summary>
        public static int FailureCount { get; private set; }

        /// <summary>
        /// True if this capability bound. Unknown names and un-probed state both answer false -
        /// the conservative direction, because every gate below is phrased so that false makes SoM
        /// do LESS.
        /// </summary>
        public static bool Ok(string capabilityName)
        {
            if (capabilityName == null) return false;
            return _byName.TryGetValue(capabilityName, out VanillaCapability c) && c.Ok;
        }

        /// <summary>The rendered capability table. Same text that was logged by <see cref="Probe"/>.</summary>
        public static string Report() => _report;

        // ===================================================================================
        // GATES. Rows report; gates decide. A gate is the question a consumer actually asks,
        // and it is the only place a fallback ladder ("either rung will do") can be expressed.
        // ===================================================================================

        /// <summary>
        /// All six sense members present ⇒ the three sense patches may install.
        ///
        /// WHY ALL SIX AND NOT THREE. The instance overloads delegate to the static ones
        /// (L4526, L4549, L4580) and <c>MonsterAI.FindClosestCreature</c> calls the static
        /// CanSenseTarget directly. If any one of the six has moved, vanilla's perception model has
        /// been restructured, and grafting SoM's ported model onto a restructured vanilla produces
        /// exactly the defect facts §2.7 exists to prevent: two perception models answering for one
        /// creature in one frame. "All of vanilla" is a coherent model; "half of each" is not.
        /// </summary>
        public static bool SensePatchesInstallable =>
            Ok(BaseAI_CanSenseTarget_Instance) && Ok(BaseAI_CanSeeTarget_Instance) && Ok(BaseAI_CanHearTarget_Instance) &&
            Ok(BaseAI_CanSenseTarget_Static) && Ok(BaseAI_CanSeeTarget_Static) && Ok(BaseAI_CanHearTarget_Static);

        /// <summary>
        /// Alert can be raised, lowered and read.
        ///
        /// WHY LOSING SetAlerted IS FATAL AND NOT MERELY A FEATURE LOSS. <c>Alert()</c> only raises;
        /// <c>SetAlerted(false)</c> is the only de-alert path. Without it SoM can escalate a creature
        /// but never de-escalate it, so creatures accumulate at Alerted - permanently MORE perception
        /// than vanilla, which rule 8 forbids. The half-capability is worse than none.
        /// </summary>
        public static bool AlertDriveAvailable =>
            Ok(BaseAI_Alert) && Ok(BaseAI_SetAlerted) && Ok(BaseAI_IsAlerted);

        /// <summary>
        /// SoM can reproduce vanilla's LOS ray exactly: same mask, same endpoints
        /// (<c>target.IsCrouching() ? target.GetCenterPoint() : target.m_eye.position</c>, L4615).
        /// A mismatch in any one of the four makes SoM and vanilla disagree about identical geometry,
        /// which is unfixable at any higher layer.
        /// </summary>
        public static bool LosGeometryAvailable =>
            Ok(BaseAI_ViewBlockMask) && Ok(Character_Eye) && Ok(Character_IsCrouching) && Ok(Character_GetCenterPoint);

        /// <summary>Either roster rung will do. BaseAIInstances is enabled-only and preferred;
        /// GetAllInstances also returns disabled AIs, which costs a liveness check per sweep.</summary>
        public static bool CreatureRosterAvailable =>
            Ok(BaseAI_BaseAIInstances) || Ok(BaseAI_GetAllInstances);

        /// <summary>Either player rung will do. GetAllPlayers gives loaded Player instances;
        /// GetAllCharacterZDOS gives replicated ZDOs, which is less but is enough for identity,
        /// position, stealth and noise - all of which are ZDO-backed.</summary>
        public static bool PlayerRosterAvailable =>
            Ok(Player_GetAllPlayers) || Ok(ZNet_GetAllCharacterZDOS);

        /// <summary>The stable <c>long</c> player key (facts §3). There is no substitute:
        /// ZDOID is not a player identity (rule 4).</summary>
        public static bool PlayerIdentityAvailable => Ok(Player_GetPlayerID);

        /// <summary>
        /// The sensing layer may sample the mist gate. When false, a positive sight answer from SoM
        /// must defer to vanilla - see the consequence text on the ParticleMist row.
        /// </summary>
        public static bool MistGateAvailable => Ok(ParticleMist_IsMistBlocked);

        /// <summary>The per-creature mist opt-out is readable. When false, assume <c>false</c>
        /// (the creature IS subject to mist) - the direction that perceives less.</summary>
        public static bool MistVisionReadable => Ok(BaseAI_MistVision);

        /// <summary>SoM may assign a target to another creature (ally calling).</summary>
        public static bool TargetWriteAvailable => Ok(MonsterAI_TargetCreature);

        /// <summary>SoM may read a creature's current target.</summary>
        public static bool TargetReadAvailable => Ok(MonsterAI_GetTargetCreature);

        /// <summary>SoM may subscribe to damage.</summary>
        public static bool DamageHookAvailable => Ok(Character_OnDamagedDelegate);

        /// <summary>SoM may add its skill-scaled sneak bonus to the walking code. Not part of
        /// <see cref="PatchLayerInstallable"/>: losing it loses one movement feature, never perception.</summary>
        public static bool SneakSpeedAvailable =>
            Ok(Character_UpdateWalking) && Ok(Character_IsEncumbered) && Ok(Character_GetSkillFactor) &&
            Ok(Character_CrouchSpeed);

        /// <summary>
        /// The single question the patch installer asks. False ⇒ install nothing; SoM stays loaded,
        /// its read-only compat surfaces keep answering, and the game runs vanilla.
        /// </summary>
        public static bool PatchLayerInstallable =>
            Probed && SensePatchesInstallable && AlertDriveAvailable && LosGeometryAvailable &&
            CreatureRosterAvailable && PlayerRosterAvailable && PlayerIdentityAvailable;

        // ===================================================================================
        // PROBE
        // ===================================================================================

        /// <summary>
        /// Resolves every capability once and logs a compact table. Idempotent. Never throws -
        /// a binding layer that can take the mod down on a bad build is the failure it exists to
        /// prevent.
        ///
        /// Call this from plugin Awake, BEFORE the patch installer. It only uses reflection over
        /// loaded types, so unlike <see cref="LayerMasks.ViewBlock"/> it is safe that early; nothing
        /// here depends on a world being loaded or on any BaseAI having Awoken.
        /// </summary>
        public static void Probe()
        {
            if (Probed) return;
            Probed = true;

            try
            {
                BuildTable();

                // ALWAYS RENDERED, CONDITIONALLY LOGGED. Report() hands the full text to anything
                // that wants it - a debug overlay, a bug-report dump - so nothing below destroys
                // information, it only declines to put it in everyone's console.
                _report = Render();

                // ---------------------------------------------------------------------
                // THE TABLE IS LOGGED ONLY WHEN IT HAS SOMETHING TO SAY
                // ---------------------------------------------------------------------
                // On a healthy launch it is twenty-five lines that all say ok, and it is strictly
                // redundant: LogFailures() below reports every failing row individually at its own
                // severity, and EvaluateFatalGates() states the verdict in one line. So the table
                // adds nothing on success - and it actively subtracts, because its impact column
                // renders as Fatal/FeatureOff on healthy rows and reads as a wall of failures to
                // anyone who has not memorised which column is which. That misreading happened.
                //
                // Failures are NEVER suppressed. FailureCount > 0 prints the whole table regardless
                // of any config, because that is the one time the shape of the whole set matters -
                // which rows failed TOGETHER is the diagnostic, and the per-row lines cannot show it.
                // Same policy, in the same words, as PatchInstaller's saga gate.
                bool verbose = SOMConfig.ShowPatchSaga != null && SOMConfig.ShowPatchSaga.Value;
                if (FailureCount > 0 || verbose) ShadowsOfMidgard.Log?.LogInfo(_report);

                LogFailures();
                EvaluateFatalGates();
            }
            catch (Exception ex)
            {
                // Reaching here means the probe itself broke, not that a member is missing. Treat it
                // as total loss of confidence: without a verified binding set SoM cannot claim its
                // perception matches vanilla's, and rule 8 says the floor is vanilla.
                _report = "[SoM/VanillaBind] capability probe failed to run: " + ex;
                Runtime.Degrade("the vanilla capability probe threw: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void BuildTable()
        {
            // -------------------------------------------------------------------------------
            // SENSE GROUP - atomic install group (rule 3)
            // -------------------------------------------------------------------------------
            const string senseConsequence =
                "sense patch group does not install (all six or none); all perception reverts to vanilla";

            Method(BaseAI_CanSenseTarget_Instance, typeof(BaseAI), "CanSenseTarget",
                new[] { typeof(Character) }, typeof(bool), false, BindImpact.Fatal, senseConsequence);

            Method(BaseAI_CanSeeTarget_Instance, typeof(BaseAI), "CanSeeTarget",
                new[] { typeof(Character) }, typeof(bool), false, BindImpact.Fatal, senseConsequence);

            Method(BaseAI_CanHearTarget_Instance, typeof(BaseAI), "CanHearTarget",
                new[] { typeof(Character) }, typeof(bool), false, BindImpact.Fatal, senseConsequence);

            // The 10-arg static is where the instance CanSenseTarget actually lands (L4526), and
            // FindClosestCreature calls it directly, bypassing every instance patch.
            Method(BaseAI_CanSenseTarget_Static, typeof(BaseAI), "CanSenseTarget",
                new[]
                {
                    typeof(Transform), typeof(Vector3), typeof(float), typeof(float), typeof(float),
                    typeof(bool), typeof(bool), typeof(Character), typeof(bool), typeof(bool)
                },
                typeof(bool), true, BindImpact.Fatal, senseConsequence);

            Method(BaseAI_CanSeeTarget_Static, typeof(BaseAI), "CanSeeTarget",
                new[]
                {
                    typeof(Transform), typeof(Vector3), typeof(float), typeof(float),
                    typeof(bool), typeof(bool), typeof(Character)
                },
                typeof(bool), true, BindImpact.Fatal, senseConsequence);

            Method(BaseAI_CanHearTarget_Static, typeof(BaseAI), "CanHearTarget",
                new[] { typeof(Transform), typeof(float), typeof(Character) },
                typeof(bool), true, BindImpact.Fatal, senseConsequence);

            // -------------------------------------------------------------------------------
            // ALERT GROUP
            // -------------------------------------------------------------------------------
            Method(BaseAI_Alert, typeof(BaseAI), "Alert", Type.EmptyTypes, typeof(void), false,
                BindImpact.Fatal,
                "no way to raise real alert state. SoM will not fall back to faking IsAlerted() - that " +
                "was v1's central defect: it neutered Alert() for every other caller, including other mods. " +
                "Patch layer does not install");

            Method(BaseAI_SetAlerted, typeof(BaseAI), "SetAlerted", new[] { typeof(bool) }, typeof(void), false,
                BindImpact.Fatal,
                "no de-alert path. SoM could escalate creatures but never de-escalate them, leaving them " +
                "pinned at Alerted - permanently more perception than vanilla (rule 8). Patch layer does not install");

            Method(BaseAI_IsAlerted, typeof(BaseAI), "IsAlerted", Type.EmptyTypes, typeof(bool), false,
                BindImpact.Fatal,
                "alert state unreadable, so the alert driver cannot debounce and the brain loses its " +
                "coarsest input. Patch layer does not install");

            // -------------------------------------------------------------------------------
            // LOS GEOMETRY
            // -------------------------------------------------------------------------------
            // Static, and initialised inside the first BaseAI.Awake - hence LayerMasks' lazy
            // resolution. This row answers "does the field EXIST", which is a different question
            // from "has it been assigned yet"; the latter is not a capability failure.
            Field(BaseAI_ViewBlockMask, typeof(BaseAI), "m_viewBlockMask", typeof(int), true,
                BindImpact.Fatal,
                "SoM's LOS cast cannot be proven to use the same mask as vanilla's (L4617). A mask short " +
                "by one layer means SoM sees through occluders vanilla stops at - more perception than " +
                "vanilla (rule 8). Patch layer does not install");

            Field(Character_Eye, typeof(Character), "m_eye", typeof(Transform), false,
                BindImpact.Fatal,
                "LOS endpoint unavailable; SoM cannot reproduce vanilla's ray (L4615). Patch layer does not install");

            Method(Character_IsCrouching, typeof(Character), "IsCrouching", Type.EmptyTypes, typeof(bool), false,
                BindImpact.Fatal,
                "cannot choose between the eye and centre endpoints the way vanilla does (L4615), so SoM " +
                "and vanilla would disagree about identical geometry. Patch layer does not install");

            Method(Character_GetCenterPoint, typeof(Character), "GetCenterPoint", Type.EmptyTypes, typeof(Vector3), false,
                BindImpact.Fatal,
                "crouched LOS endpoint unavailable (L4615). Patch layer does not install");

            // -------------------------------------------------------------------------------
            // MIST GATE
            // -------------------------------------------------------------------------------
            // WHY THIS DEGRADES ONE TERM AND IS NOT FATAL, AND WHY THE FALLBACK IS WHAT IT IS.
            //
            // Vanilla's last sight test is `if (!mistVision && IsMistBlocked(eye, target)) return false`
            // (L4621). It can only ever turn a true into a false. A SoM prefix that writes __result and
            // skips the original deletes that test, so without sampling it ourselves SoM would answer
            // "can see" in the Mistlands where vanilla answers "cannot see" - more perception than
            // vanilla, rule 8, in the one biome where sight-blocking IS the mechanic.
            //
            // Three candidate fallbacks when the member is gone:
            //   (a) treat mist as blocking nothing  -> SoM perceives MORE than vanilla. Forbidden.
            //   (b) treat mist as always blocking   -> safe by rule 8, but blinds every creature in
            //       every biome to fix a Mistlands term. Absurd.
            //   (c) keep SoM's negative answers and defer its POSITIVE ones to vanilla.
            //
            // (c) is correct and is what SoM does. The asymmetry is the whole trick: SoM answering
            // "cannot see" is always <= vanilla and is always safe to short-circuit; SoM answering
            // "can see" is only safe when SoM evaluated every term vanilla evaluates. Lose one term
            // and positive results return "no opinion" (rule 9), the original runs, and vanilla applies
            // its own mist check. The floor is exactly vanilla - neither more nor less.
            Method(ParticleMist_IsMistBlocked, typeof(ParticleMist), "IsMistBlocked",
                new[] { typeof(Vector3), typeof(Vector3) }, typeof(bool), true,
                BindImpact.TermDegraded,
                "mist can no longer contribute \"blocked\". SoM keeps suppressing sight but stops asserting " +
                "it: a positive sight result becomes \"no opinion\" and vanilla's own mist check decides");

            Field(BaseAI_MistVision, typeof(BaseAI), "m_mistVision", typeof(bool), false,
                BindImpact.TermDegraded,
                "the per-creature mist opt-out is unreadable; SoM assumes false, i.e. every creature is " +
                "subject to mist. Mistlands creatures that should see through it will not - less perception, " +
                "which is the safe direction");

            // -------------------------------------------------------------------------------
            // CREATURE ROSTER - two rungs, either will do
            // -------------------------------------------------------------------------------
            PropertyGetter(BaseAI_BaseAIInstances, typeof(BaseAI), "BaseAIInstances", typeof(List<BaseAI>), true,
                BindImpact.FeatureOff,
                "registry sweep falls back to BaseAI.GetAllInstances(), which is Awake/OnDestroy-scoped and " +
                "so includes disabled AIs; the sweep pays one extra liveness check per creature");

            Method(BaseAI_GetAllInstances, typeof(BaseAI), "GetAllInstances", Type.EmptyTypes, typeof(List<BaseAI>), true,
                BindImpact.FeatureOff,
                "the fallback roster rung. Only matters if BaseAIInstances is also gone, in which case SoM " +
                "cannot enumerate creatures at all and the patch layer does not install");

            // -------------------------------------------------------------------------------
            // TARGET READ / WRITE
            // -------------------------------------------------------------------------------
            Method(MonsterAI_GetTargetCreature, typeof(MonsterAI), "GetTargetCreature", Type.EmptyTypes,
                typeof(Character), false,
                BindImpact.FeatureOff,
                "SoM cannot read what a creature is currently fighting; the group and combat evaluators lose " +
                "their \"already engaged\" input and treat every creature as unengaged");

            // Declared on MonsterAI, NOT BaseAI (facts §1.5). Probed against MonsterAI for that reason,
            // and the resolved declaring type is reported so a future move up the hierarchy is visible
            // in the log rather than discovered by a null ally-call two releases later.
            Field(MonsterAI_TargetCreature, typeof(MonsterAI), "m_targetCreature", typeof(Character), false,
                BindImpact.FeatureOff,
                "SoM cannot hand a target to an ally; ally calling degrades to raising alert only, which is " +
                "still a real effect (vanilla's own FindEnemy then acquires normally)");

            // -------------------------------------------------------------------------------
            // THE ANIMAL HALF
            // -------------------------------------------------------------------------------
            // Both are FeatureOff rather than Fatal, and the split between them is the point:
            // losing either costs the four-second-tail fix and NOTHING ELSE. Animals keep SoM's
            // full sensing model either way, because that is delivered by the three BaseAI sense
            // prefixes and by the registry admitting the creature - neither of which is on this
            // row. An animal with no tail fix simply calms down on vanilla's own m_timeToSafe
            // timer, which is where it was before 2.0.1 and is not a rule-8 exposure.
            Field(AnimalAI_Target, typeof(AnimalAI), "m_target", typeof(Character), false,
                BindImpact.FeatureOff,
                "SoM cannot drop a fleeing animal's target the instant it loses you, so a deer keeps running " +
                "for AnimalAI.m_timeToSafe (4 s by default) after you are fully hidden. Sensing is unaffected");

            // A canary in practice: P_AnimalAI_UpdateAI is what would fail to install, and the
            // patch installer reports that itself. This row exists so the LOG names the member
            // rather than only the patch class, because "AnimalAI.UpdateAI is gone" and "our
            // prefix is broken" want very different fixes.
            Method(AnimalAI_UpdateAI, typeof(AnimalAI), "UpdateAI", new[] { typeof(float) },
                typeof(bool), false,
                BindImpact.FeatureOff,
                "the animal act patch has nothing to attach to. Animals still get SoM's sensing through the " +
                "BaseAI prefixes; only the immediate target drop is lost");

            // -------------------------------------------------------------------------------
            // DAMAGE HOOK
            // -------------------------------------------------------------------------------
            Field(Character_OnDamagedDelegate, typeof(Character), "m_onDamaged", typeof(Action<float, Character>), false,
                BindImpact.FeatureOff,
                "SoM never learns a creature was hit; escalation on damage is lost and the brain runs on sensing " +
                "alone. Strictly less perception, so no rule-8 exposure");

            // -------------------------------------------------------------------------------
            // SKILL-SCALED SNEAK SPEED (2.1.0). A movement feature, not perception: every row is
            // FeatureOff and none of them is in a patch-layer gate. Losing any one means sneaking
            // runs at vanilla speed and nothing else changes.
            // -------------------------------------------------------------------------------
            Method(Character_UpdateWalking, typeof(Character), "UpdateWalking", new[] { typeof(float) },
                typeof(void), false,
                BindImpact.FeatureOff,
                "the walking code SoM adds its sneak bonus to is gone or renamed; sneaking runs at vanilla speed");

            Method(Character_IsEncumbered, typeof(Character), "IsEncumbered", Type.EmptyTypes, typeof(bool), false,
                BindImpact.FeatureOff,
                "SoM cannot find the sneak speed in the walking code (it is found by the IsEncumbered test before " +
                "it); sneaking runs at vanilla speed");

            Method(Character_GetSkillFactor, typeof(Character), "GetSkillFactor", new[] { typeof(Skills.SkillType) },
                typeof(float), false,
                BindImpact.FeatureOff,
                "the Sneak skill cannot be read; sneaking runs at vanilla speed");

            Field(Character_CrouchSpeed, typeof(Character), "m_crouchSpeed", typeof(float), false,
                BindImpact.FeatureOff,
                "the vanilla sneak speed field is gone; the walking code has changed shape and SoM adds nothing to it");

            // -------------------------------------------------------------------------------
            // PLAYER IDENTITY AND ROSTER
            // -------------------------------------------------------------------------------
            Method(Player_GetPlayerID, typeof(Player), "GetPlayerID", Type.EmptyTypes, typeof(long), false,
                BindImpact.Fatal,
                "no stable player identity. ZDOID is not a substitute - it changes on every respawn (facts §1.6), " +
                "so tracks would orphan on death and the digest would encode a key that means nothing next life. " +
                "Patch layer does not install");

            Method(Player_GetAllPlayers, typeof(Player), "GetAllPlayers", Type.EmptyTypes, typeof(List<Player>), true,
                BindImpact.FeatureOff,
                "player roster falls back to ZNet.GetAllCharacterZDOS(), which gives replicated ZDOs instead of " +
                "loaded instances - enough for identity, position, stealth and noise, all of which are ZDO-backed");

            Method(ZNet_GetAllCharacterZDOS, typeof(ZNet), "GetAllCharacterZDOS", Type.EmptyTypes, typeof(List<ZDO>), false,
                BindImpact.FeatureOff,
                "the fallback player rung, and the only one that works with no loaded Player instances. Only " +
                "matters if GetAllPlayers is also gone, in which case the patch layer does not install");

            // -------------------------------------------------------------------------------
            // CANARIES. SoM neither calls nor patches these. They are here because SoM's design
            // rests on what they do, and a rename is the cheapest possible early warning that the
            // AI has been rewritten under us.
            // -------------------------------------------------------------------------------
            Method(MonsterAI_UpdateTarget, typeof(MonsterAI), "UpdateTarget",
                new[] { typeof(Humanoid), typeof(float), typeof(bool).MakeByRefType(), typeof(bool).MakeByRefType() },
                typeof(void), false,
                BindImpact.Advisory,
                "SoM does not patch it (the plan forbids it - private, four params, two outs). Its absence means the " +
                "20 Hz target loop has been restructured, which invalidates SoM's cost model and the premise that " +
                "\"falling through to vanilla\" is expensive rather than free (facts §2.8). Nothing switches off");

            // Declared on BaseAI at L5194, despite being the heart of MonsterAI's target acquisition.
            Method(BaseAI_FindEnemy, typeof(BaseAI), "FindEnemy", Type.EmptyTypes, typeof(Character), false,
                BindImpact.Advisory,
                "SoM does not patch it. It is the sole reason the instance CanSenseTarget patch reaches target " +
                "acquisition at all (L5206); if it is gone, that patch still installs but may no longer influence " +
                "which creature a monster picks. Nothing switches off");
        }

        // ===================================================================================
        // PROBE PRIMITIVES
        // ===================================================================================

        private static VanillaCapability Add(string name, BindImpact impact, string consequence)
        {
            var cap = new VanillaCapability(name, impact, consequence);
            _caps.Add(cap);
            // A duplicate name would make Ok() answer about the wrong row. Cheap to detect here.
            if (_byName.ContainsKey(name))
                ShadowsOfMidgard.Log?.LogError($"[SoM/VanillaBind] duplicate capability name '{name}' - the table is malformed.");
            else
                _byName[name] = cap;
            return cap;
        }

        private static void Pass(VanillaCapability cap, Type expectedOwner, Type actualOwner)
        {
            cap.Ok = true;
            // Reporting the declaring type only when it differs keeps the table narrow but still
            // surfaces a member that has migrated up or down the hierarchy - the exact silent
            // change that broke v1's ally calling.
            cap.Detail = (actualOwner != null && actualOwner != expectedOwner)
                ? "found on " + actualOwner.Name + ", expected " + expectedOwner.Name
                : "";
        }

        private static void Fail(VanillaCapability cap, string why)
        {
            cap.Ok = false;
            cap.Detail = why;
            FailureCount++;
        }

        private static void Method(string name, Type owner, string member, Type[] args, Type ret,
                                   bool expectStatic, BindImpact impact, string consequence)
        {
            VanillaCapability cap = Add(name, impact, consequence);
            try
            {
                MethodInfo mi = AccessTools.Method(owner, member, args);
                if (mi == null) { Fail(cap, "not found"); return; }
                if (mi.IsStatic != expectStatic)
                {
                    Fail(cap, "is " + (mi.IsStatic ? "static" : "an instance method") +
                              ", expected " + (expectStatic ? "static" : "an instance method"));
                    return;
                }
                if (mi.ReturnType != ret)
                {
                    Fail(cap, "returns " + mi.ReturnType.Name + ", expected " + ret.Name);
                    return;
                }
                Pass(cap, owner, mi.DeclaringType);
            }
            catch (Exception ex)
            {
                Fail(cap, ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void Field(string name, Type owner, string member, Type fieldType,
                                  bool expectStatic, BindImpact impact, string consequence)
        {
            VanillaCapability cap = Add(name, impact, consequence);
            try
            {
                // AccessTools.Field walks base types, which is what the runtime itself does when
                // resolving a field token - so this matches how SoM's direct field access will
                // actually behave, rather than being stricter than the CLR.
                FieldInfo fi = AccessTools.Field(owner, member);
                if (fi == null) { Fail(cap, "not found"); return; }
                if (fi.IsStatic != expectStatic)
                {
                    Fail(cap, "is " + (fi.IsStatic ? "static" : "an instance field") +
                              ", expected " + (expectStatic ? "static" : "an instance field"));
                    return;
                }
                if (fi.FieldType != fieldType)
                {
                    Fail(cap, "is of type " + fi.FieldType.Name + ", expected " + fieldType.Name);
                    return;
                }
                Pass(cap, owner, fi.DeclaringType);
            }
            catch (Exception ex)
            {
                Fail(cap, ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void PropertyGetter(string name, Type owner, string member, Type ret,
                                           bool expectStatic, BindImpact impact, string consequence)
        {
            VanillaCapability cap = Add(name, impact, consequence);
            try
            {
                MethodInfo getter = AccessTools.PropertyGetter(owner, member);
                if (getter == null) { Fail(cap, "not found (no getter)"); return; }
                if (getter.IsStatic != expectStatic)
                {
                    Fail(cap, "getter is " + (getter.IsStatic ? "static" : "an instance member") +
                              ", expected " + (expectStatic ? "static" : "an instance member"));
                    return;
                }
                if (getter.ReturnType != ret)
                {
                    Fail(cap, "returns " + getter.ReturnType.Name + ", expected " + ret.Name);
                    return;
                }
                Pass(cap, owner, getter.DeclaringType);
            }
            catch (Exception ex)
            {
                Fail(cap, ex.GetType().Name + ": " + ex.Message);
            }
        }

        // ===================================================================================
        // REPORTING
        // ===================================================================================

        // =====================================================================================
        // THE TWO COLUMNS MEAN DIFFERENT THINGS AND ONE OF THEM IS NOT A RESULT
        // =====================================================================================
        // The left column is the OUTCOME (ok / FAILED). The right column is c.Impact, which is a
        // fixed property of the row - how much SoM would lose IF that member ever stopped binding.
        // It is printed on every row, including the ok ones, because "which of these actually
        // matter" is the useful thing to know when reading a healthy table.
        //
        // That is a genuinely useful column and it was genuinely unreadable. Impact renders as
        // Fatal / TermDegraded / FeatureOff / Advisory - four words that look exactly like failure
        // statuses - and the old header said only "Consequences are listed for failures only",
        // which describes the '->' PROSE on line 626, not this column. A reader saw twenty-five
        // rows ending in "Fatal" under a sentence about failures and concluded the whole probe had
        // failed, on a launch where every row was ok. It happened; do not make the header vaguer.
        //
        // So the header now names both columns, the all-clear case says so in words rather than
        // leaving it to be inferred from "25/25", and the column carries a caption.
        // =====================================================================================

        private static string Render()
        {
            const string StatusHeader = "status ";
            const string ImpactCaption = "if-this-ever-breaks";

            int width = 0;
            for (int i = 0; i < _caps.Count; i++)
                if (_caps[i].Name.Length > width) width = _caps[i].Name.Length;
            if (width > 88) width = 88;
            if (width < 6) width = 6;   // "member", so the caption never overhangs a short table

            var sb = new StringBuilder(4096);
            sb.Append("[SoM/VanillaBind] capability probe: ")
              .Append(_caps.Count - FailureCount).Append('/').Append(_caps.Count)
              .Append(" bound");

            if (FailureCount > 0)
            {
                sb.Append(", ").Append(FailureCount).Append(" FAILED. Failing rows are marked FAILED ")
                  .Append("in the status column and carry a '->' explanation beneath them.");
            }
            else
            {
                // Said outright. Leaving "nothing failed" to be inferred from the ratio is what let
                // the impact column be misread as a column of verdicts.
                sb.Append(" - NOTHING FAILED, every row below is ok.");
            }

            sb.Append(" The right-hand column is not a result: it is what SoM would lose if that ")
              .Append("member ever stopped binding.").AppendLine();

            sb.Append("  ").Append(StatusHeader).Append("member".PadRight(width))
              .Append("  ").Append(ImpactCaption).AppendLine();

            for (int i = 0; i < _caps.Count; i++)
            {
                VanillaCapability c = _caps[i];
                sb.Append("  ").Append(c.Ok ? "ok     " : "FAILED ");
                sb.Append(c.Name.PadRight(width));
                sb.Append("  ").Append(c.Impact.ToString());
                if (!string.IsNullOrEmpty(c.Detail)) sb.Append("  (").Append(c.Detail).Append(')');
                sb.AppendLine();
                if (!c.Ok) sb.Append("         -> ").Append(c.Consequence).AppendLine();
            }

            sb.Append("  gates: sense=").Append(SensePatchesInstallable)
              .Append(" alert=").Append(AlertDriveAvailable)
              .Append(" losGeometry=").Append(LosGeometryAvailable)
              .Append(" creatureRoster=").Append(CreatureRosterAvailable)
              .Append(" playerRoster=").Append(PlayerRosterAvailable)
              .Append(" playerIdentity=").Append(PlayerIdentityAvailable)
              .Append(" mistGate=").Append(MistGateAvailable)
              .Append(" targetWrite=").Append(TargetWriteAvailable)
              .Append(" damageHook=").Append(DamageHookAvailable);

            return sb.ToString();
        }

        // The table above goes out as one LogInfo, which is easy to scroll past. Anything that
        // failed also gets its own line at its own severity, so it survives a log level filter and
        // shows up in a bug report where the table would not.
        private static void LogFailures()
        {
            for (int i = 0; i < _caps.Count; i++)
            {
                VanillaCapability c = _caps[i];
                if (c.Ok) continue;

                string line = $"[SoM/VanillaBind] {c.Impact}: {c.Name} - {c.Detail}. Consequence: {c.Consequence}.";
                if (c.Impact == BindImpact.Advisory) ShadowsOfMidgard.Log?.LogWarning(line);
                else if (c.Impact == BindImpact.Fatal) ShadowsOfMidgard.Log?.LogError(line);
                else ShadowsOfMidgard.Log?.LogWarning(line);
            }
        }

        // Only the gates trip Degrade, never an individual row - a row with a working fallback rung
        // must not take the mod down, and a gate is the only place that knowledge lives.
        private static void EvaluateFatalGates()
        {
            if (!SensePatchesInstallable)
            {
                Runtime.Degrade("the vanilla sense methods no longer match the shapes SoM compiled against; " +
                                "installing a partial perception override would leave two models on one creature");
                return;
            }
            if (!AlertDriveAvailable)
            {
                Runtime.Degrade("BaseAI's alert API no longer matches; SoM cannot drive alert state without " +
                                "faking IsAlerted(), which is the v1 defect this release exists to remove");
                return;
            }
            if (!LosGeometryAvailable)
            {
                Runtime.Degrade("SoM cannot reproduce vanilla's line-of-sight ray (mask or endpoints changed), " +
                                "so its answers could not be proven to stay at or below vanilla's perception");
                return;
            }
            if (!CreatureRosterAvailable)
            {
                Runtime.Degrade("no usable BaseAI roster: neither BaseAI.BaseAIInstances nor BaseAI.GetAllInstances() bound");
                return;
            }
            if (!PlayerRosterAvailable)
            {
                Runtime.Degrade("no usable player roster: neither Player.GetAllPlayers() nor ZNet.GetAllCharacterZDOS() bound");
                return;
            }
            if (!PlayerIdentityAvailable)
            {
                Runtime.Degrade("Player.GetPlayerID() did not bind; there is no stable player key and ZDOID is not a substitute");
                return;
            }

            // ON A CLEAN LAUNCH THIS IS THE ONLY LINE THE PROBE PRINTS, so it carries the count the
            // suppressed table would have shown. "25/25" and "every gate open" together are the
            // whole of what a healthy table said; anyone who wants the rows can turn ShowPatchSaga
            // on, and anyone debugging a failure gets them unasked.
            ShadowsOfMidgard.Log?.LogInfo(
                FailureCount == 0
                    ? $"[SoM/VanillaBind] {_caps.Count}/{_caps.Count} vanilla capabilities bound, every gate open. " +
                      "Patch layer clear to install. (Set ShowPatchSaga to see the full table.)"
                    : $"[SoM/VanillaBind] {FailureCount} non-fatal capability failure(s); patch layer clear to install with reduced features.");
        }
    }
}
