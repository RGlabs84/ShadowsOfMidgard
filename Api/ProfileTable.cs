using System;
using System.Collections.Generic;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// A named AI archetype: how a creature senses, expressed entirely as multipliers on SoM's
    /// own configured baselines plus three flags. Immutable once constructed.
    ///
    /// WHY MULTIPLIERS AND NOT ABSOLUTE METRES. The baselines are server-synced config
    /// (StealthConfigModel.MaxVisualRange / MaxHearingRange / VisionConeHalfAngle) and a server
    /// owner is expected to retune them. A profile written in metres would silently stop meaning
    /// what it said the moment an admin halved the global vision range; a profile written as
    /// "1.5x the world's vision range" keeps its meaning - "this thing sees half again as far as
    /// everything else" - under any tuning.
    ///
    /// WHY IMMUTABLE. The same AIProfile reference is handed to every creature carrying that
    /// profile name, and it is stored on a Directives snapshot that outlives the resolve call.
    /// Cross-cutting rule 10 forbids handing out shared MUTABLE scratch; a frozen value object is
    /// the sanctioned way to share one instance without that hazard. Every field is readonly and
    /// there is no setter anywhere.
    /// </summary>
    public sealed class AIProfile
    {
        /// <summary>Registered name, canonicalised (trimmed, lower-cased). Matching is case-insensitive.</summary>
        public readonly string Name;

        /// <summary>Multiplier on the configured visual range.</summary>
        public readonly float VisualRangeMul;

        /// <summary>Multiplier on the configured hearing range.</summary>
        public readonly float HearingRangeMul;

        /// <summary>Multiplier on the configured vision-cone half angle. The result is clamped to
        /// [0, 180] where it is applied; 180 is omnidirectional.</summary>
        public readonly float VisionConeMul;

        /// <summary>Multiplier on detection accrual per second. Higher = notices faster.</summary>
        public readonly float DetectionGainMul;

        /// <summary>Multiplier on detection decay per second. Higher = forgets faster.</summary>
        public readonly float DetectionDecayMul;

        /// <summary>Multiplier on search / give-up durations. Higher = stays interested longer.</summary>
        public readonly float GiveUpTimeMul;

        /// <summary>Baseline for SoM_ForceAlert. An explicitly present key overrides it.</summary>
        public readonly bool ForceAlert;

        /// <summary>Baseline for SoM_IgnoreLoS. An explicitly present key overrides it.</summary>
        public readonly bool IgnoreLoS;

        /// <summary>Adds mist vision on top of vanilla BaseAI.m_mistVision. OR only - a profile can
        /// grant it, never revoke it. See Directives.MistVision.</summary>
        public readonly bool MistVision;

        /// <summary>
        /// Every multiplier is sanitised here and only here, on the same bounds the ZDO dial uses
        /// (Directives.MinSenseRangeMul / MaxSenseRangeMul). One set of bounds in the whole mod.
        /// A registration is code from another assembly, so it can carry a NaN just as easily as a
        /// ZDO can, and a NaN multiplier survives Mathf.Clamp - see Sanitize.
        /// </summary>
        public AIProfile(
            string name,
            float visualRangeMul = 1f,
            float hearingRangeMul = 1f,
            float visionConeMul = 1f,
            float detectionGainMul = 1f,
            float detectionDecayMul = 1f,
            float giveUpTimeMul = 1f,
            bool forceAlert = false,
            bool ignoreLoS = false,
            bool mistVision = false)
        {
            Name = ProfileTable.Canonicalise(name);
            VisualRangeMul = Sanitize(visualRangeMul);
            HearingRangeMul = Sanitize(hearingRangeMul);
            VisionConeMul = Sanitize(visionConeMul);
            DetectionGainMul = Sanitize(detectionGainMul);
            DetectionDecayMul = Sanitize(detectionDecayMul);
            GiveUpTimeMul = Sanitize(giveUpTimeMul);
            ForceAlert = forceAlert;
            IgnoreLoS = ignoreLoS;
            MistVision = mistVision;
        }

        /// <summary>
        /// NaN and infinity resolve to 1 (vanilla-equivalent), not to a bound. Rule 8: garbage must
        /// never produce MORE perception than vanilla, and Mathf.Clamp cannot be used because both
        /// of its comparisons are false for NaN, so Mathf.Clamp(NaN, 0.1f, 10f) returns NaN.
        /// Zero and negative resolve to 1 for the same reason the ZDO dial does: they read as
        /// "no opinion", not as "blind".
        /// </summary>
        private static float Sanitize(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return 1f;
            if (v <= 0f) return 1f;
            if (v < Directives.MinSenseRangeMul) return Directives.MinSenseRangeMul;
            if (v > Directives.MaxSenseRangeMul) return Directives.MaxSenseRangeMul;
            return v;
        }
    }

    /// <summary>
    /// The registry behind the SoM_Profile ZDO key: a name -> <see cref="AIProfile"/> map that lets
    /// another mod say "this creature senses like a hunter" with a single ZDO string write and no
    /// assembly reference, no reflection, and no knowledge of SoM's internals on either side.
    /// SoM correspondingly knows nothing about that mod - there is no GUID check, no
    /// Chainloader.PluginInfos lookup and no per-mod branch anywhere in this file, and there never
    /// may be.
    ///
    /// ---------------------------------------------------------------------------------------
    /// WHY THE BUILT-INS ARE INSTALLED BY A STATIC CONSTRUCTOR
    /// ---------------------------------------------------------------------------------------
    /// A registering mod's Awake order relative to SoM's is not knowable and must not matter. The
    /// table is therefore populated by the type initialiser, which the CLR runs on first touch -
    /// so <see cref="Register(AIProfile)"/> from another plugin's Awake works whether it runs
    /// before or after SoM's, and <see cref="Get"/> from a patch works whether or not anything
    /// registered. Nothing here depends on SoM having initialised. In particular nothing here
    /// depends on ShadowsOfMidgard.Log existing: diagnostics raised before the logger is up are
    /// buffered and flushed on the first call that finds a logger, because a dropped warning is
    /// exactly the silent failure this whole contract exists to eliminate.
    ///
    /// Main-thread only, like the rest of SoM's shared state. Registration happens during plugin
    /// startup and lookups happen on the scheduler; neither is off-thread.
    ///
    /// ---------------------------------------------------------------------------------------
    /// KEEPING IT SMALL IS A DESIGN REQUIREMENT, NOT AN OVERSIGHT
    /// ---------------------------------------------------------------------------------------
    /// A large table of per-creature tunings verified only by prose is itself a risk: nothing
    /// compiles it, nothing tests it, and it rots silently against every Valheim patch. So the
    /// built-in set is six behavioural archetypes expressed as multipliers, not a catalogue of
    /// creature prefabs. Anything more specific is the consumer's to register, and it registers it
    /// in code that its own compiler checks.
    /// </summary>
    public static class ProfileTable
    {
        /// <summary>The name every unnamed and every unrecognised creature resolves to.</summary>
        public const string DefaultName = "default";

        // Ordinal-ignore-case, because the name arrives as a hand-authored string literal in
        // somebody else's source and "Hunter" vs "hunter" is not a distinction worth a support
        // thread. Ordinal (not culture-aware) so the Turkish dotless-i does not change which
        // profile a creature gets depending on the player's OS locale.
        private static readonly Dictionary<string, AIProfile> _profiles =
            new Dictionary<string, AIProfile>(StringComparer.OrdinalIgnoreCase);

        // The names shipped with SoM. Reserved: a mod may not redefine one, because two mods
        // disagreeing about what "hunter" means would make every creature's behaviour depend on
        // plugin load order - the exact non-determinism the contract is built to remove.
        private static readonly HashSet<string> _builtIn =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static AIProfile _default;

        /// <summary>The identity profile. Never null. Shared by reference; AIProfile is immutable.</summary>
        public static AIProfile Default => _default;

        static ProfileTable()
        {
            // ---------------------------------------------------------------------------
            // BUILT-IN PROFILES
            //
            // Six archetypes, each traceable to something that actually exists rather than to an
            // invented monster. The vocabulary is deliberately the vanilla one: BaseAI's real
            // knobs are m_viewRange (50), m_viewAngle (90), m_hearRange (9999) and m_mistVision
            // (assembly_valheim L3844-3850) - range, cone, hearing, mist - and these profiles move
            // exactly those four things plus SoM's own gain/decay/give-up. There is no profile
            // named after a creature prefab, because prefab names live in asset bundles, cannot be
            // verified against the decompiled assembly, and change between Valheim releases.
            //
            // Numbers are relative to SoM's shipped config baselines: 40 m sight, 25 m hearing,
            // 60 degree cone half-angle.
            // ---------------------------------------------------------------------------

            // The identity. Also the fallback for every unrecognised name, which is why it must be
            // exactly neutral: a typo must cost the consumer nothing but a log line.
            _default = Add(new AIProfile(DefaultName));

            // Awake and staying awake, with ordinary senses. This is the "guards a place" shape:
            // it never dozes off and it never wanders further than it already would, because
            // nothing about its ranges changed. Vanilla has no equivalent flag - the closest thing
            // is a creature whose alertness is re-asserted on a timer, which is precisely what
            // MistsofAvalor's hunt enforcer does by hand today.
            Add(new AIProfile("sentinel",
                giveUpTimeMul: 2.5f,
                forceAlert: true));

            // Actively hunting. Numbers are the declarative form of what MistsofAvalor's
            // AvalorHuntEnforcer does imperatively today - it widens senses to 60 m and re-asserts
            // the hunt on a timer (SURVEY-interop 5.7). 40 * 1.5 = 60 m sight, 25 * 2.4 = 60 m
            // hearing, and a cone half-angle of 60 * 3 = 180 which clamps to omnidirectional.
            // IgnoreLoS is on because an unblockable hunter is the whole point of the archetype -
            // and because saying so HERE is what lets cross-cutting rule 1 stay absolute
            // everywhere else. SoM still never infers it from alertness.
            Add(new AIProfile("hunter",
                visualRangeMul: 1.5f,
                hearingRangeMul: 2.4f,
                visionConeMul: 3f,
                detectionGainMul: 1.5f,
                detectionDecayMul: 0.5f,
                giveUpTimeMul: 4f,
                forceAlert: true,
                ignoreLoS: true));

            // Lies in wait. Narrow and short-sighted, but commits hard once it does notice and
            // gives up quickly when it loses you: 40 * 0.375 = 15 m sight, 60 * 0.5 = 30 degree
            // cone, give-up at a quarter of normal.
            Add(new AIProfile("ambusher",
                visualRangeMul: 0.375f,
                visionConeMul: 0.5f,
                detectionGainMul: 2f,
                giveUpTimeMul: 0.25f));

            // Present but effectively blind - scenery that can still be provoked by damage.
            // The multiplier floor of 0.1 is what makes this 4 m sight and 2.5 m hearing rather
            // than the 1 m the interop survey sketched; a shared bound that every multiplier obeys
            // is worth more than one profile hitting an exact number, and 4 m is already inside
            // melee reach.
            Add(new AIProfile("oblivious",
                visualRangeMul: 0.1f,
                hearingRangeMul: 0.1f,
                detectionDecayMul: 2f,
                giveUpTimeMul: 0.25f));

            // Sees through mist. Mirrors the one real vanilla knob that opens the mist gate,
            // BaseAI.m_mistVision (L3850) - which SoM honours per cross-cutting rule 2 - so a mod
            // spawning a custom Mistlands creature can grant it without SoM knowing the prefab.
            // Everything else is identity.
            Add(new AIProfile("mistwalker",
                mistVision: true));

            // DELIBERATELY ABSENT: a "vanilla" profile that turns the brain off. The only way to
            // opt a creature out is the SoMStealthExempt key. A profile that could do it would be
            // a second implementation of the first rule in the precedence order, and that rule is
            // what the entire contract hangs on.
        }

        private static AIProfile Add(AIProfile p)
        {
            _profiles[p.Name] = p;
            _builtIn.Add(p.Name);
            return p;
        }

        // -----------------------------------------------------------------------------
        // Registration.
        // -----------------------------------------------------------------------------

        /// <summary>
        /// Registers a profile. Callable from any plugin's Awake, before or after SoM's.
        /// Returns true if it was accepted.
        ///
        /// FIRST WRITER WINS, and built-in names are reserved. Both refusals log once. The
        /// alternative - last writer wins - makes behaviour depend on plugin load order, which is
        /// unknowable, untestable and the single most common source of "it works on my machine"
        /// in this ecosystem. A mod that wants different numbers registers a different name.
        /// </summary>
        public static bool Register(AIProfile profile)
        {
            Flush();

            if (profile == null)
            {
                Warn("[SoM][ProfileTable] Register(null) ignored.", error: true);
                return false;
            }

            if (string.IsNullOrEmpty(profile.Name))
            {
                Warn("[SoM][ProfileTable] a profile with a blank name was rejected. " +
                     "Profile names are matched against the SoM_Profile ZDO string and cannot be empty.",
                     error: true);
                return false;
            }

            if (_builtIn.Contains(profile.Name))
            {
                Warn($"[SoM][ProfileTable] '{profile.Name}' is a built-in profile and cannot be redefined. " +
                     "Register your own name instead - two mods disagreeing about a shared name would make " +
                     "creature behaviour depend on plugin load order.");
                return false;
            }

            if (_profiles.ContainsKey(profile.Name))
            {
                Warn($"[SoM][ProfileTable] '{profile.Name}' is already registered; the first registration wins " +
                     "and this one was ignored. Two mods are competing for one profile name.");
                return false;
            }

            _profiles[profile.Name] = profile;
            ShadowsOfMidgard.Log?.LogInfo($"[SoM][ProfileTable] registered profile '{profile.Name}'.");
            return true;
        }

        /// <summary>
        /// Convenience registration for a caller that does not want to construct an AIProfile.
        /// Returns the profile that is in force for that name afterwards - the newly registered one
        /// on success, or the existing/default one on refusal, so the caller always gets something
        /// non-null it can inspect and never has to branch on a bool it will ignore anyway.
        /// </summary>
        public static AIProfile Register(
            string name,
            float visualRangeMul = 1f,
            float hearingRangeMul = 1f,
            float visionConeMul = 1f,
            float detectionGainMul = 1f,
            float detectionDecayMul = 1f,
            float giveUpTimeMul = 1f,
            bool forceAlert = false,
            bool ignoreLoS = false,
            bool mistVision = false)
        {
            var p = new AIProfile(name, visualRangeMul, hearingRangeMul, visionConeMul,
                                  detectionGainMul, detectionDecayMul, giveUpTimeMul,
                                  forceAlert, ignoreLoS, mistVision);
            if (Register(p)) return p;
            return TryGet(p.Name, out AIProfile existing) ? existing : Default;
        }

        // -----------------------------------------------------------------------------
        // Lookup.
        // -----------------------------------------------------------------------------

        /// <summary>
        /// Resolves a profile name. NEVER returns null - an unknown name falls back to
        /// <see cref="Default"/> and warns ONCE for that name, never per frame.
        ///
        /// Once per NAME rather than once per prefab: an unrecognised name is a typo in somebody's
        /// source, so one line per distinct typo is exactly one line per actual mistake. The
        /// dedup set is bounded, because a mod writing generated garbage into SoM_Profile would
        /// otherwise turn the throttle itself into an unbounded leak.
        /// </summary>
        public static AIProfile Get(string name)
        {
            Flush();

            if (string.IsNullOrEmpty(name)) return _default;

            if (_profiles.TryGetValue(name.Trim(), out AIProfile p)) return p;

            if (_unknownWarned.Count < UnknownWarnCap && _unknownWarned.Add(name))
            {
                ShadowsOfMidgard.Log?.LogWarning(
                    $"[SoM][ProfileTable] a creature names the AI profile '{name}', which is not registered. " +
                    $"Falling back to '{DefaultName}'. Known profiles: {string.Join(", ", Names())}. " +
                    "This is reported once per distinct name.");

                if (_unknownWarned.Count == UnknownWarnCap)
                    ShadowsOfMidgard.Log?.LogWarning(
                        $"[SoM][ProfileTable] {UnknownWarnCap} distinct unknown profile names seen; " +
                        "further unknown names will be silently defaulted. Something is writing generated " +
                        "strings into the SoM_Profile key.");
            }

            return _default;
        }

        /// <summary>Non-defaulting lookup. False when the name is unregistered; logs nothing.</summary>
        public static bool TryGet(string name, out AIProfile profile)
        {
            if (string.IsNullOrEmpty(name)) { profile = _default; return false; }
            return _profiles.TryGetValue(name.Trim(), out profile);
        }

        /// <summary>True when the name resolves to a real registration rather than the fallback.</summary>
        public static bool IsRegistered(string name)
            => !string.IsNullOrEmpty(name) && _profiles.ContainsKey(name.Trim());

        /// <summary>
        /// Every registered profile name in this build, for the interop probe
        /// (SoMInterop.SupportedProfiles). Allocates a fresh array on every call - diagnostic and
        /// handshake path only, and rule 10 forbids handing out the live collection where a
        /// consumer could mutate SoM's registry through it.
        /// </summary>
        public static string[] Names()
        {
            var names = new string[_profiles.Count];
            _profiles.Keys.CopyTo(names, 0);
            Array.Sort(names, StringComparer.Ordinal);
            return names;
        }

        /// <summary>
        /// Canonical form of a profile name: trimmed, invariant-lower-cased, null-safe. Exposed so
        /// the resolver, the registry and any consumer all agree on what "the same name" means.
        /// </summary>
        public static string Canonicalise(string name)
            => string.IsNullOrEmpty(name) ? "" : name.Trim().ToLowerInvariant();

        // -----------------------------------------------------------------------------
        // Deferred diagnostics.
        //
        // Registration can legitimately happen before ShadowsOfMidgard.Log exists - that is the
        // whole point of the static-constructor design above. `Log?.LogWarning(...)` would then
        // drop the message silently, and a silently dropped warning about a compat contract is the
        // precise failure this contract was written to stop happening. So anything raised early is
        // buffered and flushed by the first call that finds a logger. Bounded, because the buffer
        // must not become a leak of its own if the logger never arrives.
        // -----------------------------------------------------------------------------

        private const int DeferredCap = 16;
        private const int UnknownWarnCap = 32;

        private struct Deferred
        {
            public bool Error;
            public string Message;
        }

        private static readonly List<Deferred> _deferred = new List<Deferred>(DeferredCap);
        private static readonly HashSet<string> _unknownWarned =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static void Warn(string message, bool error = false)
        {
            var log = ShadowsOfMidgard.Log;
            if (log != null)
            {
                if (error) log.LogError(message); else log.LogWarning(message);
                return;
            }

            if (_deferred.Count < DeferredCap)
                _deferred.Add(new Deferred { Error = error, Message = message });
        }

        /// <summary>
        /// Emits anything buffered before the logger existed. Called opportunistically from every
        /// public entry point, so it self-heals with no startup ordering to get right; also public
        /// so plugin Awake can flush explicitly the moment the logger is assigned.
        /// </summary>
        public static void FlushDeferredLog() => Flush();

        private static void Flush()
        {
            if (_deferred.Count == 0) return;

            var log = ShadowsOfMidgard.Log;
            if (log == null) return;

            for (int i = 0; i < _deferred.Count; i++)
            {
                Deferred d = _deferred[i];
                if (d.Error) log.LogError(d.Message); else log.LogWarning(d.Message);
            }
            _deferred.Clear();
        }
    }
}
