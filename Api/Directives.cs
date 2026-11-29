using System;
using System.Globalization;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Where a <see cref="Directives"/> snapshot came from. Diagnostic only - it exists so
    /// <see cref="Directives.Describe()"/> can say "SoM read nothing" as distinct from
    /// "SoM read the ZDO and it was empty", which are the two cases a compat author confuses.
    /// </summary>
    public enum DirectiveSource
    {
        /// <summary>default(Directives). Never went through the resolver. Not a valid answer.</summary>
        Unresolved = 0,

        /// <summary>SoM is not perceiving (inactive or degraded). Vanilla floor, nothing was read.</summary>
        Inert = 1,

        /// <summary>The creature has no valid ZNetView/ZDO yet. Nothing to read; defaults stand.</summary>
        NoZdo = 2,

        /// <summary>Read from the creature's ZDO. The only source that can carry an opinion.</summary>
        Zdo = 3,
    }

    /// <summary>
    /// The resolved per-creature cross-mod directive set - the READ side of the interop contract.
    ///
    /// One creature, one snapshot, resolved once per scheduler visit and stored on the scheduler's
    /// per-creature state. Every consumer of a directive reads it off this struct; nobody else
    /// touches a SoM_* ZDO key on a read path. That is the "one resolver" invariant, and it is what
    /// makes <see cref="Describe()"/> trustworthy: the diagnostic renders the same struct the
    /// patches gate on, so it cannot drift from the behaviour it claims to describe.
    ///
    /// ---------------------------------------------------------------------------------------
    /// TOTAL PRECEDENCE ORDER. Evaluated top to bottom; the first rule that fires ends resolution.
    /// ---------------------------------------------------------------------------------------
    ///
    /// 0. SoM IS NOT PERCEIVING (<see cref="Runtime.Perceiving"/> false - inactive or degraded).
    ///    => Exempt, everything else inert, Source = Inert.
    ///    WHY FIRST: the failure floor is vanilla (cross-cutting rule 8). ForceAlert, IgnoreLoS and
    ///    a SenseRangeMul above 1 all produce MORE perception than vanilla; a degraded SoM that
    ///    still honoured them would fail upward, which is the one direction that is never allowed.
    ///    The patch layer already gates on Runtime.Perceiving, so this is belt and braces - but it
    ///    is one bool test on a 1 Hz path and it removes an entire class of "which guard did we
    ///    forget" bug.
    ///
    /// 1. SoMStealthExempt == 1.
    ///    => Exempt, everything else inert, Source = Zdo. NO OTHER KEY IS READ.
    ///    WHY IT OUTRANKS EVERYTHING: exempt means "this creature runs vanilla AI". A directive is
    ///    an instruction to SoM's brain, and for an exempt creature that brain is not running, so
    ///    there is nothing for a directive to instruct. Consulting the rest would let a consumer
    ///    write a contradictory pair (Exempt=1 + ForceAlert=1) and get a half-SoM creature whose
    ///    behaviour depends on which subsystem happened to ask - exactly the silent, order-dependent
    ///    failure the interop survey indicts. It is also the cheap case: MistsofAvalor and
    ///    DvergrAllies stamp this key in bulk, and short-circuiting saves four ZDO lookups for the
    ///    entire population that opted out.
    ///
    /// 2. SoM_Profile names a registered profile.
    ///    => the profile supplies the BASELINE for ForceAlert and IgnoreLoS, and supplies the
    ///    per-channel multipliers that live on <see cref="AIProfile"/> itself.
    ///    An unregistered name falls back to <see cref="ProfileTable.Default"/> and warns once
    ///    (see ProfileTable) - never guesses, never warns per frame.
    ///
    /// 3. An explicitly PRESENT SoM_ForceAlert / SoM_IgnoreLoS key overrides the profile's value
    ///    for that key alone. Presence is tested with ZDO.GetInt(hash, out int), which is the only
    ///    vanilla primitive that distinguishes absent from explicitly-0.
    ///    WHY EXPLICIT BEATS PROFILE: a profile is a bundle picked by name, an explicit key is a
    ///    statement about this exact creature. The more specific statement wins, and it means
    ///    "hunter, but do respect walls" is expressible as profile=hunter + SoM_IgnoreLoS=0 rather
    ///    than forcing the consumer to fork the profile.
    ///
    /// 4. SoM_SenseRangeMul is a GLOBAL scalar on every sense channel, sourced ONLY from the ZDO
    ///    key. It does not compete with the profile - it multiplies on top of it.
    ///    WHY IT IS NOT PART OF RULE 3: making the key override the profile's per-channel numbers
    ///    would mean one float silently discarding three, and making them multiply-and-also-override
    ///    is not a total order at all. Keeping the key strictly orthogonal - "the archetype says
    ///    how it senses, the dial says how far" - is the only version of this that is one rule.
    ///
    /// 5. Nothing present => all defaults, brain on, vanilla-equivalent multipliers.
    ///
    /// NOTE ON A DELIBERATE OMISSION: no profile can set Exempt. The only way to turn the brain off
    /// is the Exempt key. A second path to "brain off" would be a second implementation of rule 1,
    /// and rule 1 is the rule the whole contract hangs on.
    ///
    /// ---------------------------------------------------------------------------------------
    /// WHY THERE IS NO ZDO.DataRevision CACHE. READ THIS BEFORE "OPTIMISING".
    /// ---------------------------------------------------------------------------------------
    /// The obvious cache here is "re-resolve when zdo.DataRevision changes". It is wrong, and it is
    /// wrong in the direction that makes it look right in a solo test with a stationary target.
    ///
    /// ZDO.SetPosition calls IncreaseDataRevision() when this peer owns the ZDO
    /// (assembly_valheim L62548-62556), and ZSyncTransform.OwnerSync calls SetPosition on every
    /// position change (L75161-75166). So DataRevision churns CONTINUOUSLY for every moving owned
    /// creature - which is precisely the set of creatures that matter. The cache would miss on
    /// every single one of them and hit only on creatures standing still. You would pay for the
    /// revision bookkeeping and get the invalidation behaviour of no cache at all, plus a
    /// benchmark that looks excellent because idle test dummies never move.
    ///
    /// Instead: re-read the four scalars on a fixed <see cref="RefreshIntervalSeconds"/> interval.
    /// Directives change at spawn time and essentially never after; one second of staleness is
    /// invisible, and four ZDOExtraData lookups per creature per second is not measurable. The
    /// refreshes self-stagger because ResolvedAt is stamped when each creature was first visited,
    /// and the scheduler already visits creatures on staggered laps.
    /// </summary>
    public struct Directives
    {
        // -----------------------------------------------------------------------------
        // The resolved answer.
        // -----------------------------------------------------------------------------

        /// <summary>This creature runs vanilla AI. When true every other field is inert and
        /// must not be consulted - see precedence rules 0 and 1.</summary>
        public bool Exempt;

        /// <summary>Hold this creature at Alerted or above regardless of what sensing says.</summary>
        public bool ForceAlert;

        /// <summary>
        /// Skip the line-of-sight raycast for this creature.
        ///
        /// THIS IS THE ONLY SANCTIONED WAY TO SKIP THE LOS CAST, and it is the entire reason
        /// cross-cutting rule 1 can be absolute. SoM NEVER infers a LOS skip from alertness.
        /// Vanilla's CanSeeTarget uses its `alerted` argument for exactly one thing - suppressing
        /// the field-of-view cone - and runs the view-block raycast unconditionally afterwards
        /// (see API-CORRECTIONS, CanSeeTarget verbatim). Two of the three v2 design proposals
        /// wired `alerted` into the LOS decision; that latches, because a skipped cast keeps
        /// detection pinned at maximum, which keeps the state Alerted, which keeps the cast
        /// skipped, and the only exit is leaving visual range entirely. Because a consumer that
        /// genuinely wants an unblockable hunter can say so with this key, there is no remaining
        /// argument for inferring it, ever.
        /// </summary>
        public bool IgnoreLoS;

        /// <summary>
        /// Global multiplier on every sense range for this creature. 1 = unchanged.
        /// Sanitised on read: absent, zero, negative, NaN or infinite all resolve to 1;
        /// anything else is clamped to [<see cref="MinSenseRangeMul"/>, <see cref="MaxSenseRangeMul"/>].
        /// </summary>
        public float SenseRangeMul;

        /// <summary>
        /// The resolved named profile. Never null on a snapshot produced by the resolver; it is
        /// <see cref="ProfileTable.Default"/> when the creature named none. AIProfile is immutable,
        /// so handing out the same reference to every creature on a profile is safe (rule 10 is
        /// about shared MUTABLE scratch - a frozen value object is the opposite of that).
        /// </summary>
        public AIProfile Profile;

        // -----------------------------------------------------------------------------
        // Snapshot bookkeeping. Not part of the answer; part of knowing whether the answer
        // is still fresh and where it came from.
        // -----------------------------------------------------------------------------

        /// <summary>Where this snapshot came from. Diagnostic; rendered by <see cref="Describe()"/>.</summary>
        public DirectiveSource Source;

        /// <summary>False on default(Directives). True only on a snapshot the resolver produced.</summary>
        public bool Resolved;

        /// <summary>The scheduler clock value this snapshot was resolved at. Sole staleness key.</summary>
        public float ResolvedAt;

        // -----------------------------------------------------------------------------
        // Constants.
        // -----------------------------------------------------------------------------

        /// <summary>
        /// How long a resolved snapshot is trusted. See the DataRevision note in the type comment
        /// for why this is a plain interval and not a change-tracked cache.
        /// </summary>
        public const float RefreshIntervalSeconds = 1f;

        /// <summary>Lower bound on any directive multiplier. Shared with <see cref="AIProfile"/>
        /// so there is exactly one pair of bounds in the mod.</summary>
        public const float MinSenseRangeMul = 0.1f;

        /// <summary>Upper bound on any directive multiplier.</summary>
        public const float MaxSenseRangeMul = 10f;

        /// <summary>
        /// A freshly defaulted, inert snapshot. Rule 10: this is a PROPERTY, not a static readonly
        /// field, so no caller can ever end up holding a reference to a shared instance even if
        /// this type is later promoted to a class.
        ///
        /// Note the field values: SenseRangeMul is 1, not 0. default(Directives) has SenseRangeMul
        /// == 0 and Profile == null, which would collapse every sense range to zero if it were fed
        /// straight into the range helpers. It cannot - the helpers below all route through
        /// SafeMul/SafeProfile - but do not construct one of these by hand; ask for Default.
        /// </summary>
        public static Directives Default => new Directives
        {
            Exempt = false,
            ForceAlert = false,
            IgnoreLoS = false,
            SenseRangeMul = 1f,
            Profile = ProfileTable.Default,
            Source = DirectiveSource.Unresolved,
            Resolved = false,
            ResolvedAt = 0f,
        };

        // -----------------------------------------------------------------------------
        // Staleness.
        // -----------------------------------------------------------------------------

        /// <summary>
        /// True when this snapshot must be re-resolved. Also true for an unresolved snapshot and
        /// for a snapshot from the future - Time.time restarts at zero on a world reload, and a
        /// snapshot carried across that boundary would otherwise be trusted forever.
        /// </summary>
        public bool IsStale(float now)
        {
            if (!Resolved) return true;
            float age = now - ResolvedAt;
            return age < 0f || age >= RefreshIntervalSeconds;
        }

        /// <summary>
        /// Re-resolves <paramref name="d"/> in place if it has gone stale. Returns true when a
        /// re-read actually happened. This is the call the scheduler makes once per creature visit;
        /// it is a single float compare on the overwhelming majority of visits.
        /// </summary>
        public static bool Refresh(ref Directives d, Character c, float now)
        {
            if (!d.IsStale(now)) return false;
            d = Resolve(c, now);
            return true;
        }

        /// <summary>BaseAI overload of <see cref="Refresh(ref Directives, Character, float)"/>.</summary>
        public static bool Refresh(ref Directives d, BaseAI ai, float now)
        {
            if (!d.IsStale(now)) return false;
            d = Resolve(ai, now);
            return true;
        }

        // -----------------------------------------------------------------------------
        // THE RESOLVER. One implementation. Everything else in this file calls it.
        // -----------------------------------------------------------------------------

        /// <summary>Resolves the directives for <paramref name="c"/> at scheduler time <paramref name="now"/>.</summary>
        public static Directives Resolve(Character c, float now)
        {
            // Rule 0. Vanilla floor first: a degraded or inactive SoM holds no opinion, and every
            // opinion it could hold points at MORE perception than vanilla.
            if (!Runtime.Perceiving) return Inert(now);

            // Unity's overloaded == catches a destroyed object as well as a null reference.
            if (c == null) return NoZdoResult(now);

            // Character.m_nview is what Character itself uses everywhere and is the same object a
            // GetComponent<ZNetView>() would return. v1 paid for that component lookup at seven
            // separate patch sites per creature per tick; the publicized assembly makes the field
            // directly readable, so there is no reason to.
            ZNetView nview = c.m_nview;
            if (nview == null || !nview.IsValid()) return NoZdoResult(now);

            ZDO zdo = nview.GetZDO();
            if (zdo == null) return NoZdoResult(now);

            return Resolve(zdo, now);
        }

        /// <summary>BaseAI overload. Resolves through the AI's own Character.</summary>
        public static Directives Resolve(BaseAI ai, float now)
        {
            if (!Runtime.Perceiving) return Inert(now);
            if (ai == null) return NoZdoResult(now);
            return Resolve(ai.m_character, now);
        }

        /// <summary>Convenience overload stamping <c>Time.time</c>. Main thread only.</summary>
        public static Directives Resolve(Character c) => Resolve(c, Time.time);

        /// <summary>
        /// The core resolver. Reads the ZDO and applies the total precedence order documented on
        /// the type. Nothing else in SoM may read a SoM_* directive key.
        /// </summary>
        public static Directives Resolve(ZDO zdo, float now)
        {
            if (zdo == null) return NoZdoResult(now);

            try
            {
                Directives d = Default;
                d.Source = DirectiveSource.Zdo;
                d.Resolved = true;
                d.ResolvedAt = now;

                // ---- Rule 1: Exempt outranks everything. Read shape frozen at "== 1", which is
                // what v1 shipped and what both known consumers write against. DvergrAllies writes
                // an explicit 0 for wild Dvergr on purpose (to clear a bad stamp from an older
                // build), so present-and-0 MUST read as not-exempt - never switch this to a
                // presence test.
                if (zdo.GetInt(SoMKeys.ExemptHash, 0) == 1)
                {
                    d.Exempt = true;
                    return d;   // No other key is read. See the precedence comment.
                }

                // ---- Rule 2: the named profile supplies the baseline.
                // GetString hands back the stored reference; it does not allocate. A null default
                // lets IsNullOrEmpty cover both "absent" and "present but blank" in one test.
                string profileName = zdo.GetString(SoMKeys.ProfileHash, null);
                AIProfile prof = string.IsNullOrEmpty(profileName)
                    ? ProfileTable.Default
                    : ProfileTable.Get(profileName);   // unknown name -> Default, warns once
                d.Profile = prof;

                // ---- Rule 3: an explicitly present key overrides the profile for that key alone.
                // GetInt(hash, out value) returns whether the key EXISTS - the only vanilla
                // primitive that separates absent from explicitly-0, and the thing that makes
                // "profile=hunter but do respect walls" expressible.
                d.ForceAlert = zdo.GetInt(SoMKeys.ForceAlertHash, out int forceAlertRaw)
                    ? forceAlertRaw == 1
                    : prof.ForceAlert;

                d.IgnoreLoS = zdo.GetInt(SoMKeys.IgnoreLoSHash, out int ignoreLosRaw)
                    ? ignoreLosRaw == 1
                    : prof.IgnoreLoS;

                // ---- Rule 4: the global range dial, orthogonal to the profile.
                d.SenseRangeMul = zdo.GetFloat(SoMKeys.SenseRangeMulHash, out float mulRaw)
                    ? SanitizeSenseRangeMul(mulRaw)
                    : 1f;

                return d;
            }
            catch (Exception ex)
            {
                // Rule 10: a call that cannot be answered returns a FRESH default, never a shared
                // instance and never a half-populated one. Rule 8: the default is the vanilla
                // floor, so a resolver that fails makes the creature behave like an ordinary
                // SoM creature rather than an enhanced one.
                ReportOnce("Directives.Resolve", ex);
                Directives fallback = Default;
                fallback.Source = DirectiveSource.NoZdo;
                fallback.Resolved = true;
                fallback.ResolvedAt = now;
                return fallback;
            }
        }

        // -----------------------------------------------------------------------------
        // Applying the resolved directives. These are the sanctioned call sites - a consumer
        // that multiplies the fields together by hand is a second implementation of the
        // combination rule and will drift from this one.
        // -----------------------------------------------------------------------------

        /// <summary>Effective visual range: the configured range, the global dial, then the archetype.</summary>
        public float VisualRange(float baseRange) => baseRange * SafeMul * SafeProfile.VisualRangeMul;

        /// <summary>Effective hearing range: the configured range, the global dial, then the archetype.</summary>
        public float HearingRange(float baseRange) => baseRange * SafeMul * SafeProfile.HearingRangeMul;

        /// <summary>
        /// Effective vision-cone HALF angle, clamped to [0, 180]. 180 is omnidirectional - vanilla
        /// compares Vector3.Angle(...) against the half angle, and Vector3.Angle never exceeds 180,
        /// so a half angle of 180 can never fail the cone test. The global dial deliberately does
        /// not touch the cone: SoM_SenseRangeMul is documented as a RANGE multiplier, and quietly
        /// widening the field of view off a key named "range" is the kind of surprise that gets a
        /// compat contract distrusted.
        /// </summary>
        public float ConeHalfAngle(float baseHalfAngle)
            => Mathf.Clamp(baseHalfAngle * SafeProfile.VisionConeMul, 0f, 180f);

        /// <summary>Effective detection gain per second (suspicion/alert accrual).</summary>
        public float DetectionGain(float baseGain) => baseGain * SafeProfile.DetectionGainMul;

        /// <summary>Effective detection decay per second. Higher = forgets faster.</summary>
        public float DetectionDecay(float baseDecay) => baseDecay * SafeProfile.DetectionDecayMul;

        /// <summary>Effective search / give-up duration in seconds.</summary>
        public float GiveUpTime(float baseSeconds) => baseSeconds * SafeProfile.GiveUpTimeMul;

        /// <summary>
        /// Whether the mist gate should be treated as open for this creature. OR, never override:
        /// vanilla's BaseAI.m_mistVision is the creature's own answer and a profile may only add to
        /// it. Cross-cutting rule 2 - the mist gate is sampled, and a profile that could turn
        /// m_mistVision OFF would let SoM perceive LESS than vanilla in one direction and hide a
        /// vanilla behaviour in the other.
        /// </summary>
        public bool MistVision(bool vanillaMistVision) => vanillaMistVision || SafeProfile.MistVision;

        /// <summary>
        /// SenseRangeMul with the default(Directives) hole plugged. Every helper above goes through
        /// here so that even a snapshot somebody constructed with `new Directives()` scales ranges
        /// by 1 instead of by 0.
        /// </summary>
        private float SafeMul => SenseRangeMul > 0f ? SenseRangeMul : 1f;

        /// <summary>Profile with the default(Directives) hole plugged. Same reason as SafeMul.</summary>
        private AIProfile SafeProfile => Profile ?? ProfileTable.Default;

        // -----------------------------------------------------------------------------
        // Diagnostics.
        // -----------------------------------------------------------------------------

        /// <summary>
        /// Renders THIS resolved snapshot as a stable, parseable, single-line description.
        ///
        /// HARD INVARIANT: this reads the fields the resolver produced and derives nothing. It must
        /// never grow a branch that re-reads a ZDO or re-applies a precedence rule. A self-description
        /// computed by a second implementation is worse than no self-description at all, because it
        /// reports the behaviour you wrote twice rather than the behaviour that runs.
        ///
        /// The FORMAT IS API. Keys are never renamed, never reordered; new fields are appended only.
        /// Floats are formatted with InvariantCulture - a consumer parsing "1,50" under a German
        /// locale is a real bug and it is entirely avoidable here.
        ///
        /// Allocates. Diagnostic path only; never call it per frame.
        /// </summary>
        public string Describe()
        {
            var ci = CultureInfo.InvariantCulture;
            AIProfile p = SafeProfile;

            return "som=" + SoMKeys.ContractVersion.ToString(ci)
                 + ";src=" + SourceTag(Source)
                 + ";brain=" + (Exempt ? "off" : "on")
                 + ";exempt=" + (Exempt ? "1" : "0")
                 + ";profile=" + p.Name
                 + ";forcealert=" + (ForceAlert ? "1" : "0")
                 + ";los=" + (IgnoreLoS ? "ignore" : "cast")
                 + ";sensemul=" + SafeMul.ToString("0.00", ci)
                 + ";age=" + (Resolved ? (Time.time - ResolvedAt).ToString("0.00", ci) : "n/a")
                 // Appended: the archetype's own numbers, so a consumer can confirm its profile
                 // string actually landed rather than silently falling back to default.
                 + ";p_vis=" + p.VisualRangeMul.ToString("0.00", ci)
                 + ";p_hear=" + p.HearingRangeMul.ToString("0.00", ci)
                 + ";p_cone=" + p.VisionConeMul.ToString("0.00", ci)
                 + ";p_gain=" + p.DetectionGainMul.ToString("0.00", ci)
                 + ";p_decay=" + p.DetectionDecayMul.ToString("0.00", ci)
                 + ";p_giveup=" + p.GiveUpTimeMul.ToString("0.00", ci)
                 + ";p_mist=" + (p.MistVision ? "1" : "0");
        }

        /// <summary>
        /// Resolve-then-render, for the reflection-free interop probe. This is the ONLY sanctioned
        /// consumer self-test, precisely because it cannot be a parallel implementation: it calls
        /// the resolver and prints what came back.
        /// </summary>
        public static string Describe(Character c) => Resolve(c, Time.time).Describe();

        private static string SourceTag(DirectiveSource s)
        {
            // Explicit switch rather than ToString(): enum ToString() reflects over the type and
            // allocates, and the wire tags must stay stable even if a member is ever renamed.
            switch (s)
            {
                case DirectiveSource.Inert: return "inert";
                case DirectiveSource.NoZdo: return "nozdo";
                case DirectiveSource.Zdo: return "zdo";
                default: return "unresolved";
            }
        }

        // -----------------------------------------------------------------------------
        // Internals.
        // -----------------------------------------------------------------------------

        /// <summary>Rule 0 result: SoM holds no opinion, so the creature is vanilla.</summary>
        private static Directives Inert(float now)
        {
            Directives d = Default;
            d.Exempt = true;
            d.Source = DirectiveSource.Inert;
            d.Resolved = true;
            d.ResolvedAt = now;
            return d;
        }

        /// <summary>
        /// No ZDO to read. NOT exempt: a creature whose ZNetView has not finished coming up is an
        /// ordinary SoM creature that we simply know nothing extra about, and the snapshot expires
        /// within RefreshIntervalSeconds so the real answer arrives on its own.
        /// </summary>
        private static Directives NoZdoResult(float now)
        {
            Directives d = Default;
            d.Source = DirectiveSource.NoZdo;
            d.Resolved = true;
            d.ResolvedAt = now;
            return d;
        }

        /// <summary>
        /// Applies the documented sanitising rules to a raw SoM_SenseRangeMul value.
        ///
        /// Zero and negative are DOCUMENTED as "no opinion" on the key itself, so they resolve to 1
        /// silently - that is a consumer clearing the dial, not a mistake, and warning about it
        /// would train people to ignore the log.
        ///
        /// NaN and infinity are handled explicitly because Mathf.Clamp does NOT rescue them:
        /// Clamp is two ordered comparisons, both of which are false for NaN, so Mathf.Clamp(NaN)
        /// returns NaN and it would propagate straight into a range comparison and make every
        /// distance test false. Under rule 8 the safe answer for garbage is 1 - vanilla - not the
        /// upper bound.
        /// </summary>
        private static float SanitizeSenseRangeMul(float raw)
        {
            if (float.IsNaN(raw) || float.IsInfinity(raw)) return 1f;
            if (raw <= 0f) return 1f;
            if (raw < MinSenseRangeMul) return MinSenseRangeMul;
            if (raw > MaxSenseRangeMul) return MaxSenseRangeMul;
            return raw;
        }

        // One error line per site, then silence - the resolver runs for every creature, so an
        // unthrottled throw here would bury the stack trace that lets you fix it. Runtime.Guard
        // cannot be used: it returns void or bool and the resolver returns a struct.
        private static readonly System.Collections.Generic.HashSet<string> _reported =
            new System.Collections.Generic.HashSet<string>();

        private static void ReportOnce(string site, Exception ex)
        {
            if (_reported.Add(site))
                ShadowsOfMidgard.Log?.LogError(
                    $"[SoM] Exception in {site} (further occurrences suppressed) - falling back to default directives: {ex}");
        }
    }
}
