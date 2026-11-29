using System;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// =====================================================================================
    /// THE PUBLIC, DOCUMENTED, REFLECTION-FREE CROSS-MOD SURFACE OF SHADOWS OF MIDGARD.
    /// THIS FILE IS THE INTEGRATION DOCUMENTATION. IF YOU ARE WRITING A MOD THAT TALKS TO
    /// SoM, EVERYTHING YOU NEED IS HERE AND NOTHING ELSE IS SUPPORTED.
    /// =====================================================================================
    ///
    /// WHY IT EXISTS. Before this class existed, the only way for a sibling mod to talk to SoM was
    /// to reflection-probe SoM's internals: resolve <c>ShadowsOfMidgard.AwarenessSystem</c> by name,
    /// resolve <c>GetData(Character)</c>, resolve seven <c>FieldInfo</c>s off the returned object,
    /// <c>Enum.Parse</c> two enum members, and write values into the record every frame. The interop
    /// survey scored ten realistic ways SoM v2 could restructure that record: seven of them break
    /// the consumer SILENTLY, one throws every frame forever, and two are handled. One of the seven
    /// - a write into a field named <c>AggressionLevel</c> that has never existed on the record -
    /// had been a no-op since the line was written, with a comment above it describing behaviour SoM
    /// had already removed. Nothing on either side could have noticed.
    ///
    /// Every member below is designed so that class of failure cannot happen again.
    ///
    /// -------------------------------------------------------------------------------------
    /// THE FIVE DESIGN AXIOMS. THEY ARE NOT NEGOTIABLE AND THEY EXPLAIN EVERY ODD-LOOKING CHOICE.
    /// -------------------------------------------------------------------------------------
    ///
    /// 1. **SoM knows nothing about any mod.** There is no GUID check, no
    ///    <c>Chainloader.PluginInfos</c> lookup and no per-mod branch anywhere in SoM, and there
    ///    never may be. A contract with a special case for you is a contract that breaks for the
    ///    next person.
    ///
    /// 2. **Zero assembly coupling, both directions.** No SoM-defined type appears in any signature
    ///    on this class. Every parameter and every return is a primitive (<c>bool</c>, <c>int</c>,
    ///    <c>long</c>, <c>float</c>, <c>string</c>, <c>string[]</c>) or a VANILLA type
    ///    (<c>Character</c>, <c>Player</c>, <c>ZDO</c>). You need no assembly reference to SoM and no
    ///    type resolution beyond this one class - and where a value is conceptually an enum
    ///    (alertness) it crosses as its <c>int</c> ordinal, so you never have to
    ///    <c>Enum.Parse</c> anything. <c>Enum.Parse</c> on a missing member THROWS, and that is the
    ///    single loudest failure the survey found.
    ///
    /// 3. **Methods, not just constants.** <see cref="ContractVersion"/> is a <c>const</c> for
    ///    source-compatible callers, but <see cref="GetContractVersion"/> exists because a
    ///    <c>const</c> read at compile time is baked into YOUR assembly's IL. A consumer that
    ///    referenced SoM at build time and then ran against a different SoM would keep believing the
    ///    number it compiled against. A method call cannot be constant-folded and cannot lie.
    ///
    /// 4. **Unconditional on your side.** You write your keys once, at spawn, owner-gated, and never
    ///    branch on whether SoM is installed or which version it is. With no SoM present the writes
    ///    are inert ZDO fields that cost nothing. A conditional remedy has as many silent failure
    ///    modes as it has conditions; this contract is designed to have zero conditions on the
    ///    consumer side.
    ///
    /// 5. **Fail safe AND loud.** Safe means falling back to already-shipped behaviour, never to a
    ///    guess. Loud means a log line AND a machine-readable signal you can act on without
    ///    reflecting into SoM - that signal is <see cref="GetAck(Character)"/>.
    ///
    /// -------------------------------------------------------------------------------------
    /// WHAT THIS CLASS DOES NOT REPLACE
    /// -------------------------------------------------------------------------------------
    /// <see cref="StealthExemption"/> and the v1 <c>AwarenessData</c> / <c>AwarenessSystem</c>
    /// surface in <c>Compat/LegacyAwareness.cs</c> are FROZEN. Old builds of MistsofAvalor and
    /// DvergrAllies are in the wild, cannot be recompiled, and resolve those by fully-qualified name.
    /// They keep their v1 names, signatures and semantics forever. SoMInterop is the v2 ADDITION.
    /// Nothing here changes anything there.
    ///
    /// In particular <c>StealthExemption.IsExempt</c> keeps meaning literally "does this ZDO carry
    /// <c>SoMStealthExempt == 1</c> right now" - it is a verifier for your own stamp, not SoM's
    /// resolved opinion. The resolved question has its own name here:
    /// <see cref="IsBrainOff(Character)"/>. Re-pointing the old one at the resolved answer would
    /// make a consumer start counting strikes against a perfectly healthy SoM.
    ///
    /// -------------------------------------------------------------------------------------
    /// HOW TO CALL THIS FROM A MOD THAT DOES NOT REFERENCE SoM
    /// -------------------------------------------------------------------------------------
    /// <code>
    ///   // Once, at Awake. Null means SoM is not installed; do not treat that as an error.
    ///   Type som = AccessTools.TypeByName("ShadowsOfMidgard.SoMInterop");
    ///
    ///   // Version handshake. Gate NOTHING on it - log it and move on (axiom 4).
    ///   int version = som == null
    ///       ? 0
    ///       : (int)AccessTools.Method(som, "GetContractVersion", Type.EmptyTypes).Invoke(null, null);
    ///
    ///   // Per-creature write, at spawn, owner-gated, unconditional:
    ///   //   an OLD SoM sees SoMStealthExempt and stands aside - today's known-good behaviour;
    ///   //   a NEW SoM sees the directives and honours them - strictly better;
    ///   //   NO SoM sees two inert ZDO fields.
    ///   zdo.Set("SoM_Profile", "hunter");
    ///
    ///   // Verification, later, with NO reflection at all:
    ///   int ack = zdo.GetInt("SoM_Ack", 0);
    ///   if (ack == 0) { /* SoM never resolved this creature. Log it. */ }
    ///   if (ack > 0 &amp;&amp; ack &lt; 2) { /* older SoM; my v2 directives are being ignored. Log it. */ }
    /// </code>
    ///
    /// -------------------------------------------------------------------------------------
    /// GUARANTEES THIS CLASS MAKES TO YOU
    /// -------------------------------------------------------------------------------------
    /// - **Nothing here ever throws.** Every body is wrapped. An exception inside SoM must never
    ///   surface inside your patch. Every failure returns a documented sentinel instead.
    /// - **Nothing here ever returns null** where you would dereference it. String returns are
    ///   <c>""</c> at worst; array returns are empty arrays at worst.
    /// - **Nothing here hands you shared mutable state** (cross-cutting rule 10). Arrays are freshly
    ///   built per call. There is no object whose fields you can write into and no instance two
    ///   callers can fight over.
    /// - **Nothing here allocates** on the members you would poll (the <c>Is*</c>, <c>Get*</c> and
    ///   <c>TryGetTrack</c> families). The members that DO allocate say so on the member:
    ///   <see cref="SupportedKeys"/>, <see cref="SupportedProfiles"/>, <see cref="RetiredKeys"/>,
    ///   <see cref="Describe(Character)"/>, <see cref="DescribeTrack(Character, long)"/> and
    ///   <see cref="Report"/>. Those are handshake and diagnostic paths - do not put them in
    ///   <c>Update</c>.
    /// - **Reading never writes.** No query on this class causes SoM to touch a ZDO. In particular
    ///   <see cref="GetAck(Character)"/> does not acknowledge; the ack is written only by the owning
    ///   peer from SoM's own evaluation pass.
    ///
    /// -------------------------------------------------------------------------------------
    /// SENTINELS - THE COMPLETE LIST
    /// -------------------------------------------------------------------------------------
    /// A query SoM cannot answer never guesses. It returns:
    ///   <see cref="DetectionUnknown"/> (-1f) for a detection or an age,
    ///   <see cref="AlertnessUnknown"/> (-1) for an alertness ordinal or a count,
    ///   <see cref="TriUnknown"/> (-1) for a tri-state flag,
    ///   <c>false</c> for a plain bool, <c>""</c> for a string, an empty array for an array.
    /// "SoM has no opinion" and "SoM says no" are different answers and the sentinels keep them
    /// distinguishable, because conflating them is how a consumer ends up acting on a default.
    ///
    /// Main thread only, like every other part of SoM.
    /// </summary>
    public static class SoMInterop
    {
        // =============================================================================
        // VERSION AND PRESENCE
        // =============================================================================

        /// <summary>
        /// The interop contract version this build implements. Currently 2.
        ///
        /// Present as a <c>const</c> for callers that reference SoM at compile time. If you resolve
        /// SoM by reflection, call <see cref="GetContractVersion"/> instead - see axiom 3.
        ///
        /// It is an alias of <see cref="SoMKeys.ContractVersion"/> so there is exactly one number in
        /// the assembly and the value written into <c>SoM_Ack</c> is provably the same one reported
        /// here. Two copies of a version number is how a handshake starts lying.
        /// </summary>
        public const int ContractVersion = SoMKeys.ContractVersion;

        /// <summary>
        /// The contract version this build implements.
        ///
        /// <code>
        ///   Type t = AccessTools.TypeByName("ShadowsOfMidgard.SoMInterop");
        ///   int v = (int)AccessTools.Method(t, "GetContractVersion", Type.EmptyTypes).Invoke(null, null);
        /// </code>
        ///
        /// Version 1 was v1.x: only <c>SoMStealthExempt</c> existed, and nothing was ever
        /// acknowledged - so a v1 SoM is detected by <c>SoM_Ack</c> never appearing, not by this
        /// method, which did not exist either.
        ///
        /// Version 2 added the tiered directive keys, the replicated digest and the ack.
        ///
        /// The number is bumped ONLY when the meaning of an existing key changes. Adding a new key
        /// does not bump it: you detect a new key by writing it and seeing it honoured, which costs
        /// you no branch. A version check that gates behaviour is exactly the conditional axiom 4
        /// exists to remove - log this, do not branch on it.
        /// </summary>
        public static int GetContractVersion() => SoMKeys.ContractVersion;

        /// <summary>
        /// SoM's own plugin version string, e.g. <c>"2.0.1"</c>. For your log line only - never
        /// parse it and never branch on it. The contract version is the only thing with defined
        /// compatibility semantics. Never null.
        /// </summary>
        /// <remarks>
        /// A plain return of the compile-time constant, with no guard, because there is nothing
        /// here that can fail: it is a <c>const string</c> generated from version.txt by the build.
        /// Every other member of this class is wrapped; this one has no body to wrap.
        /// </remarks>
        public static string GetModVersion() => ShadowsOfMidgard.ModVersion;

        /// <summary>
        /// Always true. If you can call it, SoM is loaded.
        ///
        /// It exists so that presence detection is an explicit, documented, permanent member rather
        /// than an incidental side effect of some other type resolving. The survey's Finding A is
        /// exactly that failure: a consumer used the existence of
        /// <c>ShadowsOfMidgard.AwarenessSystem</c> as its presence test, so any rename of an
        /// internal type would have made it print a cheerful "no stealth mod detected" and silently
        /// skip every verification it owned. THIS is the type to probe for. It will never be
        /// renamed, moved out of the <c>ShadowsOfMidgard</c> namespace, or made non-static.
        ///
        /// Presence is not health: SoM can be present and inert. See <see cref="IsActive"/> and
        /// <see cref="IsDegraded"/>.
        /// </summary>
        public static bool IsPresent() => true;

        /// <summary>
        /// Whether SoM's simulation is running at all. False before the world is up, false during
        /// teardown, and false when the mod is switched off. When false, every creature behaves
        /// exactly as vanilla and no directive has any effect.
        /// </summary>
        public static bool IsActive() => Runtime.Active;

        /// <summary>
        /// Whether SoM has fallen back to vanilla perception because something it depends on did not
        /// bind on this game build.
        ///
        /// A degraded SoM is deliberately indistinguishable from an absent one in terms of
        /// BEHAVIOUR: it holds no opinion, honours no directive, and writes no acknowledgement. That
        /// last part is on purpose - if a degraded SoM acknowledged your creature you would believe
        /// your directives were being honoured while they were being ignored, which is the silent
        /// failure this whole contract exists to eliminate. <c>SoM_Ack == 0</c> while
        /// <c>IsDegraded()</c> is true is the correct, honest pair of answers.
        /// </summary>
        public static bool IsDegraded() => Runtime.Degraded;

        /// <summary>Why SoM degraded, or <c>""</c> when it has not. For your log line. Never null.</summary>
        public static string GetDegradedReason() => Runtime.Degraded ? (Runtime.DegradedReason ?? "") : "";

        // =============================================================================
        // THE KEYS - so you never hardcode a string
        // =============================================================================
        //
        // Every key below is a plain ZDO field. You write it with vanilla's own
        // zdo.Set(...) and read it with vanilla's own zdo.GetInt(...) - no reflection, no
        // reference to SoM. These accessors exist so that a mod that DOES resolve SoM can ask
        // for the spelling rather than repeating a literal that would then have to be kept in
        // sync by hand across three codebases, which is exactly what happened with
        // "SoMStealthExempt" (three independent copies of the literal, no shared header).
        //
        // The `SoM_` prefix is RESERVED. Do not invent keys in it; SoM reports unrecognised
        // ones rather than guessing at them.

        /// <summary>
        /// <c>"SoMStealthExempt"</c>. ZDO <b>int</b>. You write it. <c>1</c> = this creature opts out
        /// of SoM entirely and uses pure vanilla AI. Anything else, INCLUDING an explicit <c>0</c>
        /// and including absent, means not exempt - so writing <c>0</c> is the documented way to
        /// clear a stamp an older build of your own mod left behind.
        ///
        /// FROZEN FOREVER at contract v1 semantics. This is the one key a mod can write with total
        /// confidence that every SoM that has ever shipped and every SoM that ever will honours it
        /// identically.
        /// </summary>
        public static string ExemptKey() => SoMKeys.Exempt;

        /// <summary>
        /// <c>"SoM_ForceAlert"</c>. ZDO <b>int</b>. You write it. <c>1</c> holds every one of this
        /// creature's per-player tracks at Alerted or above regardless of what its senses say;
        /// <c>0</c> explicitly says "do not", which overrides whatever a named profile would have
        /// set. Absent means "no opinion" and the profile (or the default) decides.
        ///
        /// Presence is distinguished from an explicit zero, so <c>profile=hunter</c> plus
        /// <c>SoM_ForceAlert=0</c> is a meaningful, supported combination.
        /// </summary>
        public static string ForceAlertKey() => SoMKeys.ForceAlert;

        /// <summary>
        /// <c>"SoM_IgnoreLoS"</c>. ZDO <b>int</b>. You write it. <c>1</c> skips the line-of-sight
        /// raycast for this creature.
        ///
        /// THIS IS THE ONLY SANCTIONED WAY TO BYPASS LINE OF SIGHT, and it is deliberately the only
        /// one. SoM never infers a LOS skip from a creature being alerted, because vanilla's own
        /// <c>alerted</c> flag suppresses the field-of-view cone and nothing else - the view-block
        /// raycast after it is unconditional. Inferring a skip latches: the stale "I can see you"
        /// pins detection at maximum, which pins the state at Alerted, which keeps the cast skipped,
        /// and the only exit is leaving visual range entirely. If you want an unblockable hunter,
        /// say so with this key and SoM will do exactly that, on purpose, for that creature only.
        /// </summary>
        public static string IgnoreLoSKey() => SoMKeys.IgnoreLoS;

        /// <summary>
        /// <c>"SoM_SenseRangeMul"</c>. ZDO <b>float</b>. You write it. A global multiplier on every
        /// sense RANGE for this creature; <c>1</c> is unchanged. Sanitised on read: absent, zero,
        /// negative, NaN and infinity all resolve to 1, and anything else is clamped to
        /// <c>[0.1, 10]</c>.
        ///
        /// It multiplies on top of a named profile rather than competing with it - the profile says
        /// how the creature senses, this dial says how far. It deliberately does NOT widen the vision
        /// cone: quietly changing a field of view from a key named "range" is the kind of surprise
        /// that gets a compat contract distrusted.
        /// </summary>
        public static string SenseRangeMulKey() => SoMKeys.SenseRangeMul;

        /// <summary>
        /// <c>"SoM_Profile"</c>. ZDO <b>string</b>. You write it. Names one of SoM's AI archetypes -
        /// see <see cref="SupportedProfiles"/> for the exact strings this build knows. Empty or
        /// absent means the default archetype. Matching is case-insensitive and the value is trimmed.
        ///
        /// An unregistered name falls back to the default archetype and warns once for that name.
        /// It is never guessed at and never partially applied, so a typo costs you a log line and
        /// whatever your explicit keys already said - not a creature that behaves in a way nobody
        /// asked for.
        ///
        /// NO PROFILE CAN TURN THE BRAIN OFF. The only way to opt a creature out is
        /// <see cref="ExemptKey"/>. A second path to "brain off" would be a second implementation of
        /// the first rule in the precedence order, and that rule is what the entire contract hangs
        /// on.
        /// </summary>
        public static string ProfileKey() => SoMKeys.Profile;

        /// <summary>
        /// <c>"SoM_Ack"</c>. ZDO <b>int</b>. <b>SoM writes it; you only ever read it.</b>
        ///
        /// This is the reflection-free verifier and it is the most useful member of the whole
        /// contract. The owning peer sets it to its contract version once it has actually resolved
        /// a creature that carries at least one of the keys above. Reading it proves SoM REACHED AND
        /// RESOLVED your creature - which is strictly stronger than proving SoM can read a ZDO, and
        /// it is genuinely independent of anything you patch. A self-test that measures your own
        /// patch is worse than no self-test; this one measures SoM.
        ///
        /// <code>
        ///   int ack = zdo.GetInt("SoM_Ack", 0);
        ///   if (ack == 0)  { /* SoM never resolved this creature: absent, degraded, or not yet. */ }
        ///   if (ack &lt; 2)   { /* an older SoM resolved it; my v2 directives are being ignored.  */ }
        /// </code>
        ///
        /// Do not write this key. A consumer-written ack would make SoM's own read-compare see the
        /// value it was about to write and skip it, and the channel would report "SoM resolved this"
        /// for a creature SoM had never seen - the exact lie the channel exists to prevent.
        /// </summary>
        public static string AckKey() => SoMKeys.Ack;

        /// <summary>
        /// <c>"SoM_Digest"</c>. ZDO <b>byte[]</b>. SoM writes it; you should not read it directly.
        ///
        /// It is the replicated per-player detection state, one row per tracked player keyed on
        /// <c>Player.GetPlayerID()</c>. The byte layout is an internal encoding and is NOT part of
        /// this contract - it carries a layout version specifically so it can change. Ask
        /// <see cref="TryGetTrack"/> and the <c>GetTrack*</c> family instead; they decode it for you,
        /// they validate it against hostile input, and they transparently prefer live state when
        /// this peer happens to own the creature.
        ///
        /// The accessor exists so that a diagnostic tool can report the field's presence and size
        /// without hardcoding the string.
        /// </summary>
        public static string DigestKey() => SoMKeys.Digest;

        /// <summary>
        /// Every ZDO key this build recognises, as exact strings. Freshly allocated per call
        /// (rule 10 - you are never handed SoM's own collection). Handshake and diagnostics only.
        ///
        /// Order is stable and is the tier order: the frozen v1 flag, then the four directive keys
        /// you write, then the two SoM writes.
        /// </summary>
        public static string[] SupportedKeys()
        {
            try
            {
                return new[]
                {
                    SoMKeys.Exempt,
                    SoMKeys.ForceAlert,
                    SoMKeys.IgnoreLoS,
                    SoMKeys.SenseRangeMul,
                    SoMKeys.Profile,
                    SoMKeys.Digest,
                    SoMKeys.Ack,
                };
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.SupportedKeys", ex);
                return new string[0];
            }
        }

        /// <summary>
        /// Keys a previous SoM honoured and this one no longer does. Empty in this build.
        ///
        /// IT EXISTS EMPTY ON PURPOSE. The rule it encodes is that SoM may never silently ignore a
        /// key it used to honour: a retired key stops appearing in <see cref="SupportedKeys"/>,
        /// starts appearing here, and encountering one on a ZDO logs a warning naming the key and
        /// what replaced it. A consumer can therefore detect its own obsolescence with one call,
        /// instead of discovering it as behaviour that quietly stopped happening. Shipping the
        /// member empty is what makes that promise checkable from day one.
        ///
        /// Freshly allocated per call. Never null.
        /// </summary>
        public static string[] RetiredKeys() => new string[0];

        /// <summary>
        /// Every AI profile name registered in this build, including any another mod registered, in
        /// stable sorted order. Freshly allocated per call. Never null.
        ///
        /// The built-in set is six behavioural archetypes expressed as multipliers on SoM's own
        /// server-synced baselines - <c>default</c>, <c>sentinel</c>, <c>hunter</c>,
        /// <c>ambusher</c>, <c>oblivious</c>, <c>mistwalker</c>. It is deliberately small: a large
        /// table of per-creature tunings verified only by prose is itself a liability, because
        /// nothing compiles it and nothing tests it. Anything more specific than an archetype is
        /// yours to register, in code your own compiler checks.
        /// </summary>
        public static string[] SupportedProfiles()
        {
            try
            {
                return ProfileTable.Names() ?? new string[0];
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.SupportedProfiles", ex);
                return new string[0];
            }
        }

        /// <summary>
        /// Whether this build recognises <paramref name="keyOrProfile"/> - either an exact ZDO key
        /// string or a registered profile name.
        ///
        /// Keys match exactly (they are hashed on the wire, so case matters). Profile names match
        /// case-insensitively and are trimmed, matching how the <c>SoM_Profile</c> value itself is
        /// resolved - so this answers the same question the resolver will answer, not a stricter one.
        ///
        /// Allocation-free. False for null.
        /// </summary>
        public static bool Supports(string keyOrProfile)
        {
            if (string.IsNullOrEmpty(keyOrProfile)) return false;

            try
            {
                if (string.Equals(keyOrProfile, SoMKeys.Exempt, StringComparison.Ordinal)) return true;
                if (string.Equals(keyOrProfile, SoMKeys.ForceAlert, StringComparison.Ordinal)) return true;
                if (string.Equals(keyOrProfile, SoMKeys.IgnoreLoS, StringComparison.Ordinal)) return true;
                if (string.Equals(keyOrProfile, SoMKeys.SenseRangeMul, StringComparison.Ordinal)) return true;
                if (string.Equals(keyOrProfile, SoMKeys.Profile, StringComparison.Ordinal)) return true;
                if (string.Equals(keyOrProfile, SoMKeys.Digest, StringComparison.Ordinal)) return true;
                if (string.Equals(keyOrProfile, SoMKeys.Ack, StringComparison.Ordinal)) return true;

                return ProfileTable.IsRegistered(keyOrProfile);
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.Supports", ex);
                return false;
            }
        }

        // =============================================================================
        // SENTINELS
        // =============================================================================

        /// <summary>Returned by every detection and age query SoM cannot answer. Real detections are
        /// 0..1 and real ages are non-negative, so -1 can never be mistaken for one.</summary>
        public const float DetectionUnknown = -1f;

        /// <summary>Returned by every alertness and count query SoM cannot answer. Real alertness
        /// ordinals are 0..3 and real counts are non-negative.</summary>
        public const int AlertnessUnknown = -1;

        /// <summary>Tri-state "SoM has no opinion". See <see cref="GetTrackCanSee"/>.</summary>
        public const int TriUnknown = -1;

        /// <summary>Tri-state "no".</summary>
        public const int TriNo = 0;

        /// <summary>Tri-state "yes".</summary>
        public const int TriYes = 1;

        /// <summary>Alertness ordinal: this creature has not noticed anything.</summary>
        public const int AlertnessUnaware = 0;

        /// <summary>Alertness ordinal: something is off, but it does not know what.</summary>
        public const int AlertnessSuspicious = 1;

        /// <summary>Alertness ordinal: it knows you are there and is coming. This is the rung that
        /// opens attacks - a consumer that wants "awake and fighting" wants
        /// <c>GetCreatureAlertness(c) &gt;= 2</c>.</summary>
        public const int AlertnessAlerted = 2;

        /// <summary>Alertness ordinal: actively fighting.</summary>
        public const int AlertnessEngaged = 3;

        // =============================================================================
        // PER-CREATURE QUERIES. All pure reads. All allocation-free. None ever writes.
        // =============================================================================

        /// <summary>
        /// Whether SoM is currently simulating this creature ON THIS PEER: registered, owned here,
        /// not exempt, alive, networked, and SoM perceiving.
        ///
        /// <code>
        ///   bool driving = (bool)AccessTools.Method(som, "IsDriving", new[]{ typeof(Character) })
        ///                                   .Invoke(null, new object[]{ character });
        /// </code>
        ///
        /// FALSE IS NOT AN ERROR AND USUALLY IS NOT EVEN INTERESTING. In Valheim the peer nearest a
        /// creature owns it, so in multiplayer most creatures are driven by somebody else's client
        /// most of the time. If you want to know whether SoM has an opinion about a creature at all
        /// - which is nearly always the real question - use <see cref="GetAck(Character)"/>, which is
        /// replicated, or the track queries below, which read the owning peer's published state.
        ///
        /// Allocation-free.
        /// </summary>
        public static bool IsDriving(Character c)
        {
            // Unity's overloaded ==, deliberately: it reports a DESTROYED Character as null, while
            // `is null` and ReferenceEquals both bypass it and would march on into a corpse.
            if (c == null) return false;

            try
            {
                if (!Runtime.Perceiving) return false;
                return CreatureRegistry.TryGet(c, out CreatureState st) && st != null && st.Drivable;
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.IsDriving", ex);
                return false;
            }
        }

        /// <summary>
        /// SoM's RESOLVED answer to "is my stealth brain switched off for this creature" - the
        /// question <see cref="StealthExemption.IsExempt(Character)"/> deliberately does NOT answer.
        ///
        /// True when the creature carries <c>SoMStealthExempt == 1</c>, and also true whenever SoM
        /// itself is inactive or degraded, because a SoM that is not perceiving runs no brain for
        /// anybody. True for a null or destroyed creature, which is the conservative direction: if
        /// you are using this to decide whether to run your own fallback, run it.
        ///
        /// USE THIS, NOT <c>IsExempt</c>, WHEN YOU ARE ASKING WHETHER SoM IS IN CHARGE. Use
        /// <c>IsExempt</c> when you are verifying that your own stamp round-tripped through the ZDO -
        /// that is a different question with a different right answer, and the survey's axiom 3
        /// exists because conflating them makes a consumer strike against a healthy mod.
        ///
        /// Costs a handful of hashed ZDO lookups. Cheap, but not free - if you poll it per creature
        /// per frame, cache it for a second the way SoM does internally.
        /// </summary>
        public static bool IsBrainOff(Character c)
        {
            if (c == null) return true;

            try
            {
                // Through the ONE directive resolver. Never a second implementation of precedence:
                // a self-description computed by a parallel implementation reports the behaviour you
                // wrote twice rather than the behaviour that runs.
                return Directives.Resolve(c, Time.time).Exempt;
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.IsBrainOff", ex);
                return true;
            }
        }

        /// <summary>
        /// The acknowledgement value on this creature's ZDO, or 0 for none. THE VERIFIER.
        /// See <see cref="AckKey"/> for the full interpretation table.
        ///
        /// <code>
        ///   int ack = (int)AccessTools.Method(som, "GetAck", new[]{ typeof(Character) })
        ///                             .Invoke(null, new object[]{ character });
        /// </code>
        ///
        /// PURE. Reading it does not cause SoM to acknowledge the creature, does not register it and
        /// does not touch the ZDO. If reading could ack, then polling "has SoM acknowledged this
        /// yet" would ack it by asking and the answer would always be yes - a mirror instead of a
        /// probe. The write lives on the owner's evaluation pass and nowhere else.
        ///
        /// You do not need SoM loaded to read this: it is a plain ZDO int and
        /// <c>zdo.GetInt("SoM_Ack", 0)</c> gives you the same number with no reflection at all. This
        /// overload exists for callers that already hold a <c>Character</c> and would otherwise have
        /// to resolve its ZNetView themselves.
        ///
        /// Allocation-free.
        /// </summary>
        public static int GetAck(Character c)
        {
            if (c == null) return 0;

            try
            {
                return TrackDigest.ReadAck(c);
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.GetAck", ex);
                return 0;
            }
        }

        /// <summary><see cref="ZDO"/> overload of <see cref="GetAck(Character)"/>, for a caller that
        /// already has the ZDO in hand at spawn time. Equally pure.</summary>
        public static int GetAck(ZDO zdo)
        {
            try
            {
                return TrackDigest.ReadAck(zdo);
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.GetAck(ZDO)", ex);
                return 0;
            }
        }

        /// <summary>
        /// Whether SoM has resolved this creature under THIS contract version or later - i.e.
        /// <c>GetAck(c) &gt;= </c><see cref="ContractVersion"/>.
        ///
        /// False therefore covers three genuinely different situations, and if you are writing a
        /// diagnostic you want to tell them apart with <see cref="GetAck(Character)"/> instead:
        /// ack 0 means SoM never reached the creature; ack below the contract version means an
        /// older SoM reached it and is ignoring your newer directives; and a creature carrying no
        /// SoM keys at all is never acknowledged because there is nothing to acknowledge.
        /// </summary>
        public static bool HasAcknowledged(Character c) => GetAck(c) >= SoMKeys.ContractVersion;

        /// <summary>
        /// This creature's overall alertness as a <see cref="VanillaAlertness"/> ordinal
        /// (0 Unaware, 1 Suspicious, 2 Alerted, 3 Engaged), or <see cref="AlertnessUnknown"/> when
        /// SoM has nothing to say about it.
        ///
        /// It is the HIGHEST rung across every player the creature is tracking, because vanilla's
        /// alert flag is per creature and not per target - a creature alerted by anybody is alerted.
        /// It is deliberately not read off the most-detected player's row: the ladder has hysteresis,
        /// so a row decaying from 0.45 to 0.35 is still Alerted while a row climbing to 0.38 has not
        /// escalated yet, and reading the rung off the best-detection row would drop the creature out
        /// of Alerted at the exact moment a second player closes in.
        ///
        /// Answers from live state when this peer drives the creature and from the owning peer's
        /// replicated digest otherwise, so it is correct on every client rather than only on the
        /// host. Allocation-free.
        ///
        /// If all you want is "is this thing awake", vanilla's own <c>BaseAI.IsAlerted()</c> answers
        /// that with no mod involvement at all - SoM drives the real flag rather than faking it, and
        /// that is deliberate.
        /// </summary>
        public static int GetCreatureAlertness(Character c)
        {
            if (c == null) return AlertnessUnknown;

            try
            {
                return TrackDigest.TryResolveCreature(c, out _, out VanillaAlertness state)
                    ? (int)state
                    : AlertnessUnknown;
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.GetCreatureAlertness", ex);
                return AlertnessUnknown;
            }
        }

        /// <summary>
        /// The highest detection level, 0..1, this creature holds against any tracked player, or
        /// <see cref="DetectionUnknown"/> when SoM has nothing to say.
        ///
        /// THIS IS NOT THE NUMBER TO PUT ON A PLAYER-FACING INDICATOR. It describes whoever this
        /// creature is most aware of, which in a group is somebody else. A UI that renders it shows
        /// a perfectly hidden player a red gem because a friend across the valley is being chased -
        /// which is precisely the v1 defect the whole v2 overhaul exists to fix. For "how well is
        /// THIS player hidden", use <see cref="GetTrackDetection"/> with that player's id.
        ///
        /// Allocation-free.
        /// </summary>
        public static float GetCreatureDetection(Character c)
        {
            if (c == null) return DetectionUnknown;

            try
            {
                return TrackDigest.TryResolveCreature(c, out float detection, out _)
                    ? detection
                    : DetectionUnknown;
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.GetCreatureDetection", ex);
                return DetectionUnknown;
            }
        }

        // =============================================================================
        // PER-PLAYER QUERIES. The point of v2.
        // =============================================================================
        //
        // Perception is a relation between an observer and a target, so every question below takes
        // BOTH. v1 kept one awareness record per creature computed against the local player and
        // nothing else, which is why in multiplayer a creature either saw everybody or nobody.
        //
        // The player key is ALWAYS the `long` from Player.GetPlayerID(), never a ZDOID. A player's
        // ZDOID changes on every respawn - Game.SpawnPlayer instantiates a fresh prefab - so a
        // ZDOID-keyed lookup silently starts missing the moment its subject dies once.

        /// <summary>
        /// <c>Player.GetPlayerID()</c>, null-safe, or 0 when it cannot be resolved.
        ///
        /// <code>
        ///   long id = (long)AccessTools.Method(som, "GetPlayerId", new[]{ typeof(Player) })
        ///                              .Invoke(null, new object[]{ player });
        /// </code>
        ///
        /// Zero is not a valid identity - vanilla returns it for a player whose ZNetView is not up
        /// yet - and every query below refuses it rather than matching some arbitrary row.
        ///
        /// You do not need SoM for this; it is vanilla. It is here so that a consumer has one
        /// obvious, documented place to get the key the rest of this class expects, instead of
        /// discovering by experiment which of Valheim's several player identifiers is the right one.
        /// </summary>
        public static long GetPlayerId(Player p)
        {
            if (p == null) return 0L;

            try
            {
                return p.GetPlayerID();
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.GetPlayerId", ex);
                return 0L;
            }
        }

        /// <summary>
        /// Everything SoM knows about one (creature, player) pair, in one call, with no allocation
        /// and no SoM type crossing the boundary.
        ///
        /// <code>
        ///   // Compile-time consumers:
        ///   if (SoMInterop.TryGetTrack(creature, playerId,
        ///           out float detection, out int alertness,
        ///           out bool canSee, out bool canHear, out float timeSinceSeen)) { ... }
        /// </code>
        ///
        /// If you are calling by reflection, the scalar <c>GetTrack*</c> members below are far easier
        /// to invoke than an <c>object[]</c> full of by-ref slots; they all resolve through this same
        /// path, so they cannot disagree with it.
        ///
        /// RETURNS FALSE, AND WRITES THE VANILLA FLOOR TO EVERY OUT PARAMETER, when SoM has nothing
        /// to say: null creature, zero player id, a player this creature is not tracking, or a
        /// creature nobody has published anything about. The floor is "detects nothing, unaware,
        /// senses nothing, never seen" - a legitimate-looking answer, which is exactly why the bool
        /// matters and why <paramref name="timeSinceSeen"/> comes back as 3600 rather than 0. Zero
        /// would mean "sensed this instant", the direction that grants more perception than the
        /// truth.
        ///
        /// WHERE THE ANSWER COMES FROM. If this peer is simulating the creature, from live state -
        /// unquantised, current, and the same data SoM's own patches gate on. Otherwise from the
        /// owning peer's replicated digest: quantised to 1/255 on detection and 0.25 s on age, and
        /// up to about five seconds stale, because SoM deliberately does not republish a creature
        /// whose state has barely moved. Both rungs are normal; the second one is what makes this
        /// correct on a client rather than only on the host.
        /// </summary>
        public static bool TryGetTrack(Character c, long playerId,
                                       out float detection, out int alertness,
                                       out bool canSee, out bool canHear, out float timeSinceSeen)
        {
            detection = 0f;
            alertness = AlertnessUnaware;
            canSee = false;
            canHear = false;
            timeSinceSeen = Track.NeverSeen;

            try
            {
                // The ONE track resolver. Every member in this section goes through it, so the
                // scalar getters and this one can never report different things about the same pair.
                if (!TrackDigest.TryResolveTrack(c, playerId, out DigestTrack t)) return false;

                detection = t.Detection;
                alertness = (int)t.State;
                canSee = t.CanSee;
                canHear = t.CanHear;
                timeSinceSeen = t.TimeSinceSeen;
                return true;
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.TryGetTrack", ex);
                detection = 0f;
                alertness = AlertnessUnaware;
                canSee = false;
                canHear = false;
                timeSinceSeen = Track.NeverSeen;
                return false;
            }
        }

        /// <summary>
        /// Whether this creature currently holds a memory of this player at all.
        ///
        /// False does NOT mean "cannot see them" - it means SoM is not modelling that pair right
        /// now, which is the normal state for a player who is far away, logged out, or has not been
        /// near this creature since it last pruned. Allocation-free.
        /// </summary>
        public static bool IsTracking(Character c, long playerId)
        {
            try
            {
                return TrackDigest.TryResolveTrack(c, playerId, out _);
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.IsTracking", ex);
                return false;
            }
        }

        /// <summary>
        /// How well this creature detects THIS player, 0..1, or <see cref="DetectionUnknown"/> when
        /// SoM has nothing to say about the pair.
        ///
        /// This is the number a player-facing stealth indicator should render, for the local
        /// player's own id and nobody else's. Allocation-free.
        /// </summary>
        public static float GetTrackDetection(Character c, long playerId)
        {
            try
            {
                return TrackDigest.TryResolveTrack(c, playerId, out DigestTrack t)
                    ? t.Detection
                    : DetectionUnknown;
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.GetTrackDetection", ex);
                return DetectionUnknown;
            }
        }

        /// <summary>
        /// This creature's alertness ordinal TOWARDS THIS PLAYER (0..3), or
        /// <see cref="AlertnessUnknown"/>.
        ///
        /// Distinct from <see cref="GetCreatureAlertness"/>, which is the creature's overall rung
        /// across everybody. A creature can be Engaged with one player and Unaware of another in the
        /// same frame - that is the entire point of v2 - and the two members answer those two
        /// different questions. Allocation-free.
        /// </summary>
        public static int GetTrackAlertness(Character c, long playerId)
        {
            try
            {
                return TrackDigest.TryResolveTrack(c, playerId, out DigestTrack t)
                    ? (int)t.State
                    : AlertnessUnknown;
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.GetTrackAlertness", ex);
                return AlertnessUnknown;
            }
        }

        /// <summary>
        /// Tri-state: <see cref="TriYes"/>, <see cref="TriNo"/> or <see cref="TriUnknown"/> for
        /// "does this creature currently see this player".
        ///
        /// An <c>int</c> and not a <c>bool</c> because "SoM says no" and "SoM has no opinion" are
        /// genuinely different answers and a bool cannot carry both - collapsing them is how a
        /// consumer ends up acting on a default it mistook for a measurement. Allocation-free.
        /// </summary>
        public static int GetTrackCanSee(Character c, long playerId)
        {
            try
            {
                if (!TrackDigest.TryResolveTrack(c, playerId, out DigestTrack t)) return TriUnknown;
                return t.CanSee ? TriYes : TriNo;
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.GetTrackCanSee", ex);
                return TriUnknown;
            }
        }

        /// <summary>Tri-state "does this creature currently hear this player". Same contract as
        /// <see cref="GetTrackCanSee"/>. Allocation-free.</summary>
        public static int GetTrackCanHear(Character c, long playerId)
        {
            try
            {
                if (!TrackDigest.TryResolveTrack(c, playerId, out DigestTrack t)) return TriUnknown;
                return t.CanHear ? TriYes : TriNo;
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.GetTrackCanHear", ex);
                return TriUnknown;
            }
        }

        /// <summary>
        /// Tri-state "did this creature's last line-of-sight cast to this player succeed".
        ///
        /// This is the raw geometric fact including the mist gate, NOT "can see": range, the
        /// field-of-view cone, visibility, hiding and camouflage are all separate terms.
        /// A creature can have clear line of sight to a player it cannot see. Allocation-free.
        /// </summary>
        public static int GetTrackHadLineOfSight(Character c, long playerId)
        {
            try
            {
                if (!TrackDigest.TryResolveTrack(c, playerId, out DigestTrack t)) return TriUnknown;
                return t.HadLos ? TriYes : TriNo;
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.GetTrackHadLineOfSight", ex);
                return TriUnknown;
            }
        }

        /// <summary>
        /// Seconds since this creature last actually sensed this player, or
        /// <see cref="DetectionUnknown"/> when SoM has nothing to say about the pair.
        ///
        /// A pair that has never been sensed reports <c>3600</c> (<see cref="Track.NeverSeen"/>),
        /// not 0. Zero means "sensed this instant" and would hand a give-up or search comparison one
        /// free tick of knowledge about a player nobody has ever noticed.
        ///
        /// Replicated values are quantised to 0.25 s and saturate at 63.5 s - every consumer of an
        /// age has made its decision long before a minute has passed, so the extra bytes per player
        /// per creature would buy a distinction nothing can act on. Allocation-free.
        /// </summary>
        public static float GetTrackTimeSinceSeen(Character c, long playerId)
        {
            try
            {
                return TrackDigest.TryResolveTrack(c, playerId, out DigestTrack t)
                    ? t.TimeSinceSeen
                    : DetectionUnknown;
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.GetTrackTimeSinceSeen", ex);
                return DetectionUnknown;
            }
        }

        // =============================================================================
        // DIRECTIVE WRITERS
        // =============================================================================
        //
        // These are convenience wrappers over vanilla ZDO writes. You never NEED them - every key
        // is a plain ZDO field you can set yourself with no reference to SoM, which is axiom 4 and
        // is the supported way to stamp a creature at spawn. They exist so that a mod that already
        // resolves SoM does not have to repeat a key literal, and so that the validation SoM applies
        // on read is applied at the point of the mistake instead of silently at the point of use.
        //
        // RETURN VALUE, PRECISELY:
        //   true  - the value is set on a ZDO THIS PEER OWNS. It will replicate and it will persist.
        //   false - either there was no valid ZDO to write to (nothing happened), or the write did
        //           happen but this peer does not own the ZDO, in which case the owner's next send
        //           overwrites it.
        //
        // A non-owner write is still PERFORMED rather than refused, so behaviour is never worse than
        // the raw zdo.Set() you would otherwise have written. But the ownership fact is reported
        // through the return value rather than swallowed, because "my write silently did nothing"
        // is the failure mode this contract exists to eliminate. If you get false, re-stamp from an
        // owner-gated site later - a repair pass on a timer is the known-good idiom, and it is
        // needed anyway for creatures whose Awake beats their ZNetView.

        /// <summary>
        /// Sets or clears <c>SoMStealthExempt</c>. <c>true</c> writes 1 (this creature runs pure
        /// vanilla AI); <c>false</c> writes an explicit 0.
        ///
        /// WRITING AN EXPLICIT 0 IS MEANINGFUL AND SUPPORTED - it is how you clear a stamp an older
        /// build of your own mod left on a creature that should now be simulated. It is not the same
        /// as <see cref="ClearExempt(Character)"/>, which removes the field entirely.
        /// </summary>
        public static bool SetExempt(Character c, bool exempt) => SetExempt(ZdoOf(c), exempt);

        /// <summary><see cref="ZDO"/> overload of <see cref="SetExempt(Character, bool)"/>, for a
        /// caller stamping at spawn from a <c>ZNetView</c> it already holds.</summary>
        public static bool SetExempt(ZDO zdo, bool exempt) => WriteInt(zdo, SoMKeys.ExemptHash, exempt ? 1 : 0);

        /// <summary>Removes <c>SoMStealthExempt</c> entirely, so the creature reads as "no opinion".
        /// See <see cref="SetExempt(Character, bool)"/> for why an explicit 0 is different.</summary>
        public static bool ClearExempt(Character c) => ClearExempt(ZdoOf(c));

        /// <summary><see cref="ZDO"/> overload of <see cref="ClearExempt(Character)"/>.</summary>
        public static bool ClearExempt(ZDO zdo) => RemoveInt(zdo, SoMKeys.ExemptHash);

        /// <summary>
        /// Sets <c>SoM_ForceAlert</c> to 1 or an explicit 0. See <see cref="ForceAlertKey"/>.
        ///
        /// An explicit 0 is not the same as absent: 0 overrides a named profile's own force-alert
        /// baseline for this creature, whereas absent lets the profile decide. That is what makes
        /// "hunter, but do let it calm down" expressible without forking the profile.
        /// </summary>
        public static bool SetForceAlert(Character c, bool on) => SetForceAlert(ZdoOf(c), on);

        /// <summary><see cref="ZDO"/> overload of <see cref="SetForceAlert(Character, bool)"/>.</summary>
        public static bool SetForceAlert(ZDO zdo, bool on) => WriteInt(zdo, SoMKeys.ForceAlertHash, on ? 1 : 0);

        /// <summary>Removes <c>SoM_ForceAlert</c>, handing the decision back to the profile.</summary>
        public static bool ClearForceAlert(Character c) => ClearForceAlert(ZdoOf(c));

        /// <summary><see cref="ZDO"/> overload of <see cref="ClearForceAlert(Character)"/>.</summary>
        public static bool ClearForceAlert(ZDO zdo) => RemoveInt(zdo, SoMKeys.ForceAlertHash);

        /// <summary>
        /// Sets <c>SoM_IgnoreLoS</c> to 1 or an explicit 0. See <see cref="IgnoreLoSKey"/> for why
        /// this key is the only sanctioned way to bypass line of sight and why SoM will never infer
        /// it for you.
        /// </summary>
        public static bool SetIgnoreLoS(Character c, bool on) => SetIgnoreLoS(ZdoOf(c), on);

        /// <summary><see cref="ZDO"/> overload of <see cref="SetIgnoreLoS(Character, bool)"/>.</summary>
        public static bool SetIgnoreLoS(ZDO zdo, bool on) => WriteInt(zdo, SoMKeys.IgnoreLoSHash, on ? 1 : 0);

        /// <summary>Removes <c>SoM_IgnoreLoS</c>, handing the decision back to the profile.</summary>
        public static bool ClearIgnoreLoS(Character c) => ClearIgnoreLoS(ZdoOf(c));

        /// <summary><see cref="ZDO"/> overload of <see cref="ClearIgnoreLoS(Character)"/>.</summary>
        public static bool ClearIgnoreLoS(ZDO zdo) => RemoveInt(zdo, SoMKeys.IgnoreLoSHash);

        /// <summary>
        /// Sets <c>SoM_SenseRangeMul</c>. See <see cref="SenseRangeMulKey"/>.
        ///
        /// The value is written as given and sanitised on read - zero and negative resolve to 1
        /// ("no opinion"), and anything else is clamped to <c>[0.1, 10]</c>. NaN and infinity are
        /// REFUSED here rather than written: they are always a bug on the writing side, they survive
        /// <c>Mathf.Clamp</c> (every comparison against NaN is false, so clamping returns NaN), and
        /// a NaN multiplier would poison every distance comparison downstream in a way that looks
        /// like a creature that simply never notices anything. Refusing returns false and logs once.
        /// </summary>
        public static bool SetSenseRangeMul(Character c, float mul) => SetSenseRangeMul(ZdoOf(c), mul);

        /// <summary><see cref="ZDO"/> overload of <see cref="SetSenseRangeMul(Character, float)"/>.</summary>
        public static bool SetSenseRangeMul(ZDO zdo, float mul)
        {
            if (float.IsNaN(mul) || float.IsInfinity(mul))
            {
                WarnOnce("SoMInterop.SetSenseRangeMul.nonfinite",
                    "[SoM/Interop] a mod tried to write a non-finite value into " + SoMKeys.SenseRangeMul +
                    ". Refused - a NaN multiplier survives clamping and silently makes every distance " +
                    "comparison false. Write a finite value; the read side clamps it to [0.1, 10].");
                return false;
            }

            if (zdo == null) return false;

            try
            {
                zdo.Set(SoMKeys.SenseRangeMulHash, mul);
                return IsOwner(zdo);
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.SetSenseRangeMul", ex);
                return false;
            }
        }

        /// <summary>Removes <c>SoM_SenseRangeMul</c>. Equivalent in effect to writing 1, but it also
        /// takes the field off the ZDO so it stops being serialised.</summary>
        public static bool ClearSenseRangeMul(Character c) => ClearSenseRangeMul(ZdoOf(c));

        /// <summary><see cref="ZDO"/> overload of <see cref="ClearSenseRangeMul(Character)"/>.</summary>
        public static bool ClearSenseRangeMul(ZDO zdo)
        {
            if (zdo == null) return false;

            try
            {
                zdo.RemoveFloat(SoMKeys.SenseRangeMulHash);
                return IsOwner(zdo);
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.ClearSenseRangeMul", ex);
                return false;
            }
        }

        /// <summary>
        /// Sets <c>SoM_Profile</c> to a named AI archetype. See <see cref="ProfileKey"/> and
        /// <see cref="SupportedProfiles"/>.
        ///
        /// The name is canonicalised (trimmed and lower-cased) before it is written, so the value on
        /// the ZDO is exactly what SoM's resolver will match and a round-trip read gives back what
        /// you wrote. A name this build does not recognise is still WRITTEN, and warns once: another
        /// plugin may register it later, plugin load order is unknowable, and refusing the write
        /// would make the outcome depend on which mod's Awake ran first - which is the
        /// non-determinism this whole contract is built to remove.
        ///
        /// A null or empty name clears the profile; see <see cref="ClearProfile(Character)"/>.
        /// </summary>
        public static bool SetProfile(Character c, string profileName) => SetProfile(ZdoOf(c), profileName);

        /// <summary><see cref="ZDO"/> overload of <see cref="SetProfile(Character, string)"/>.</summary>
        public static bool SetProfile(ZDO zdo, string profileName)
        {
            if (zdo == null) return false;

            try
            {
                string canonical = ProfileTable.Canonicalise(profileName);

                if (canonical.Length != 0 && !ProfileTable.IsRegistered(canonical))
                    WarnOnce("SoMInterop.SetProfile." + canonical,
                        "[SoM/Interop] a mod set " + SoMKeys.Profile + " = '" + canonical +
                        "', which is not registered in this build. The write was kept - another plugin may " +
                        "register it later and load order is not knowable - but if nothing does, the creature " +
                        "falls back to the default archetype and keeps whatever the explicit keys said. " +
                        "Known profiles: " + string.Join(", ", ProfileTable.Names()) + ".");

                zdo.Set(SoMKeys.ProfileHash, canonical);
                return IsOwner(zdo);
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.SetProfile", ex);
                return false;
            }
        }

        /// <summary>
        /// Clears <c>SoM_Profile</c> back to the default archetype.
        ///
        /// It writes the EMPTY STRING rather than removing the field, because vanilla's ZDO has
        /// <c>RemoveInt</c>, <c>RemoveFloat</c> and <c>RemoveVec3</c> but no <c>RemoveString</c>.
        /// The resolver treats absent and empty identically, so the effect is the same; the only
        /// difference is one empty string still being serialised with the ZDO.
        /// </summary>
        public static bool ClearProfile(Character c) => ClearProfile(ZdoOf(c));

        /// <summary><see cref="ZDO"/> overload of <see cref="ClearProfile(Character)"/>.</summary>
        public static bool ClearProfile(ZDO zdo)
        {
            if (zdo == null) return false;

            try
            {
                zdo.Set(SoMKeys.ProfileHash, "");
                return IsOwner(zdo);
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.ClearProfile", ex);
                return false;
            }
        }

        // =============================================================================
        // DIAGNOSTICS. These ALLOCATE. Never call them per frame.
        // =============================================================================

        /// <summary>
        /// One stable, parseable, human-readable line describing exactly what SoM will do for this
        /// creature, and why.
        ///
        /// <code>
        ///   string s = (string)AccessTools.Method(som, "Describe", new[]{ typeof(Character) })
        ///                                 .Invoke(null, new object[]{ character });
        ///   // mod=2.0.1;active=1;degraded=0;driving=1;tracks=2;alert=2;det=0.62;
        ///   // som=2;src=zdo;brain=on;exempt=0;profile=hunter;forcealert=1;los=ignore;sensemul=1.00;age=0.13;
        ///   // p_vis=1.50;...;digest=ok;ver=1;bytes=25;rows=2;brain=on;rung=Alerted;ack=2;[<id> 0.62 Alerted see los 0.0s]
        /// </code>
        ///
        /// THE HARD INVARIANT THAT MAKES IT WORTH READING: the directive section is rendered by the
        /// same resolver SoM's patches gate on, and the track section is decoded by the same reader
        /// every query uses. It cannot become a parallel implementation, which is the only way a
        /// self-description is ever trustworthy - a description computed by a second implementation
        /// reports the behaviour that was written twice, not the behaviour that runs.
        ///
        /// THE FORMAT IS API. Keys are never renamed and never reordered; new fields are appended
        /// only. Floats are invariant-culture, because a consumer parsing "1,50" under a German
        /// locale is a real bug and it is entirely avoidable here.
        ///
        /// Never null and never throws. Allocates - this is a log line, not a poll.
        /// </summary>
        public static string Describe(Character c)
        {
            if (c == null) return "mod=" + GetModVersion() + ";creature=null";

            try
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;

                bool driving = IsDriving(c);
                bool haveCreature = TrackDigest.TryResolveCreature(c, out float det, out VanillaAlertness rung);

                int tracks;
                if (driving && CreatureRegistry.TryGet(c, out CreatureState st) && st != null && st.Tracks != null)
                    tracks = st.Tracks.Count;
                else
                    tracks = TrackDigest.ReadSlotCount(ZdoOf(c));

                return "mod=" + GetModVersion()
                     + ";active=" + (Runtime.Active ? "1" : "0")
                     + ";degraded=" + (Runtime.Degraded ? "1" : "0")
                     + ";driving=" + (driving ? "1" : "0")
                     + ";tracks=" + tracks.ToString(ci)
                     + ";alert=" + (haveCreature ? ((int)rung).ToString(ci) : "n/a")
                     + ";det=" + (haveCreature ? det.ToString("0.00", ci) : "n/a")
                     // The resolver's own rendering. One implementation, appended verbatim.
                     + ";" + Directives.Describe(c)
                     // The replicated view, decoded through the one validating reader.
                     + ";" + TrackDigest.Describe(ZdoOf(c));
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.Describe", ex);
                return "mod=" + GetModVersion() + ";error=1";
            }
        }

        /// <summary>
        /// One line describing what this creature knows about ONE player, and which source answered.
        ///
        /// <code>
        ///   // player=76561198000000000;src=live;det=0.62;alert=2;see=1;hear=0;los=1;seen=1;age=0.13
        /// </code>
        ///
        /// <c>src</c> is <c>live</c> when this peer is simulating the creature, <c>digest</c> when
        /// the answer came off the wire from whichever peer owns it, and <c>none</c> when SoM has
        /// nothing to say. That field is the one people actually need in a bug report: "SoM is not
        /// tracking this pair" and "SoM is tracking it and says zero" look identical in every other
        /// number on the line.
        ///
        /// Same format rules as <see cref="Describe(Character)"/>. Never null, never throws,
        /// allocates.
        /// </summary>
        public static string DescribeTrack(Character c, long playerId)
        {
            try
            {
                var ci = System.Globalization.CultureInfo.InvariantCulture;

                if (c == null) return "player=" + playerId.ToString(ci) + ";src=none;creature=null";
                if (playerId == 0L) return "player=0;src=none;reason=invalid_player_id";

                if (!TrackDigest.TryResolveTrack(c, playerId, out DigestTrack t))
                    return "player=" + playerId.ToString(ci) + ";src=none";

                // "live" exactly when the live rung of the one resolver would have answered - the
                // same condition, not a guess reconstructed from the values.
                bool live = IsDriving(c) &&
                            CreatureRegistry.TryGet(c, out CreatureState st) &&
                            st != null && st.Tracks != null && st.Tracks.TryGet(playerId, out _);

                return "player=" + playerId.ToString(ci)
                     + ";src=" + (live ? "live" : "digest")
                     + ";det=" + t.Detection.ToString("0.00", ci)
                     + ";alert=" + ((int)t.State).ToString(ci)
                     + ";see=" + (t.CanSee ? "1" : "0")
                     + ";hear=" + (t.CanHear ? "1" : "0")
                     + ";los=" + (t.HadLos ? "1" : "0")
                     + ";seen=" + (t.HasEverSeen ? "1" : "0")
                     + ";age=" + (t.HasEverSeen ? t.TimeSinceSeen.ToString("0.00", ci) : "never");
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.DescribeTrack", ex);
                return "player=" + playerId + ";src=none;error=1";
            }
        }

        /// <summary>
        /// <see cref="Player"/> convenience for <see cref="DescribeTrack(Character, long)"/>. Safe
        /// with a null player - a dedicated server has no <c>Player.m_localPlayer</c> at all, and a
        /// diagnostic that throws there is a diagnostic nobody can run where it is most needed.
        /// </summary>
        public static string DescribeTrack(Character c, Player p) => DescribeTrack(c, GetPlayerId(p));

        /// <summary>
        /// One line describing SoM itself: version, contract, whether it is running, and what it
        /// bound against on this game build. For a consumer's startup log.
        ///
        /// It gates NOTHING - which is the entire point. A version line that something branches on
        /// is a conditional, and a conditional remedy has as many silent failure modes as it has
        /// conditions.
        ///
        /// Never null, never throws, allocates.
        /// </summary>
        public static string Report()
        {
            try
            {
                return "[SoM] " + ShadowsOfMidgard.ModName
                     + " v" + GetModVersion()
                     + " contract=" + SoMKeys.ContractVersion
                     + " active=" + (Runtime.Active ? "1" : "0")
                     + " degraded=" + (Runtime.Degraded ? "1" : "0")
                     + (Runtime.Degraded ? " (" + GetDegradedReason() + ")" : "")
                     + " creatures=" + CreatureRegistry.Count
                     + " players=" + PlayerRegistry.Count
                     + " capabilities=" + (VanillaBind.Probed
                            ? (VanillaBind.Capabilities.Count - VanillaBind.FailureCount) + "/" + VanillaBind.Capabilities.Count
                            : "unprobed")
                     + " profiles=" + string.Join(",", SupportedProfiles());
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.Report", ex);
                return "[SoM] report unavailable";
            }
        }

        // =============================================================================
        // INTERNALS
        // =============================================================================

        /// <summary>
        /// The creature's ZDO, or null. Reads the publicized <c>Character.m_nview</c> rather than
        /// paying a <c>GetComponent</c> per call - it is the same object vanilla itself uses
        /// everywhere, and this class is reached from foreign code at unknown frequency.
        /// </summary>
        private static ZDO ZdoOf(Character c)
        {
            if (c == null) return null;

            try
            {
                ZNetView nview = c.m_nview;
                if (nview == null || !nview.IsValid()) return null;
                return nview.GetZDO();
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.ZdoOf", ex);
                return null;
            }
        }

        private static bool IsOwner(ZDO zdo)
        {
            try
            {
                return zdo != null && zdo.IsOwner();
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.IsOwner", ex);
                return false;
            }
        }

        // The two int primitives every directive writer above funnels through, so that the
        // ownership contract and the exception contract are implemented exactly once.
        private static bool WriteInt(ZDO zdo, int hash, int value)
        {
            if (zdo == null) return false;

            try
            {
                zdo.Set(hash, value);
                return IsOwner(zdo);
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.WriteInt", ex);
                return false;
            }
        }

        private static bool RemoveInt(ZDO zdo, int hash)
        {
            if (zdo == null) return false;

            try
            {
                zdo.RemoveInt(hash);
                return IsOwner(zdo);
            }
            catch (Exception ex)
            {
                ReportOnce("SoMInterop.RemoveInt", ex);
                return false;
            }
        }

        // One line per distinct site, then silence for the session.
        //
        // Every member of this class is called by code SoM does not control, at a frequency SoM does
        // not control, from inside patch bodies SoM cannot see. An unthrottled log from here would
        // be tens of thousands of lines a minute and would bury the one stack trace that could
        // actually be acted on.
        //
        // Runtime.Guard is deliberately not used: it takes a delegate, so every call would capture a
        // closure - a heap allocation on members this file promises are allocation-free.
        private static readonly System.Collections.Generic.HashSet<string> _reported =
            new System.Collections.Generic.HashSet<string>();

        // The dedup set is BOUNDED. Most sites are fixed method names and there are a few dozen of
        // them, but one - the unregistered-profile warning - is keyed on a string another mod chose.
        // A consumer writing generated profile names would otherwise turn the throttle itself into
        // an unbounded leak inside the class whose whole job is to be safe to call from code we do
        // not control. ProfileTable caps its own unknown-name warnings for exactly this reason.
        private const int ReportCap = 64;

        private static bool FirstTime(string site)
        {
            if (_reported.Count >= ReportCap) return false;
            return _reported.Add(site);
        }

        private static void ReportOnce(string site, Exception ex)
        {
            if (!FirstTime(site)) return;

            ShadowsOfMidgard.Log?.LogError(
                $"[SoM/Interop] {site} threw and answered with its documented 'no opinion' value " +
                $"(further occurrences suppressed). A sibling mod may be receiving defaults from SoM's " +
                $"public contract surface: {ex}");
        }

        private static void WarnOnce(string site, string message)
        {
            if (!FirstTime(site)) return;
            ShadowsOfMidgard.Log?.LogWarning(message + " (reported once)");
        }
    }
}
