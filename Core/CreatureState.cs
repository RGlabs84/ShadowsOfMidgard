using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Everything SoM knows about ONE creature: its resolved components, its per-player
    /// <see cref="TrackTable"/>, the directives another mod has declared for it, and the
    /// bookkeeping the scheduler and the replication layer need.
    ///
    /// WHY THIS TYPE EXISTS AT ALL. v1 re-derived the same handful of facts about a creature on
    /// every single call into every single patch. The measured shape (brain survey §4.3) was four
    /// <c>GetComponent</c> calls and two string-hashed ZDO lookups per creature per 20 Hz tick,
    /// for every loaded creature including ones this peer does not own, before any actual work
    /// happened. Resolving that set once and hanging it off a record is the single largest
    /// mechanical saving in the overhaul, and it is what the brain survey's carry-forward list
    /// (§11) asks for by name.
    ///
    /// UNITY NULL SEMANTICS - READ THIS BEFORE TOUCHING A CACHED REFERENCE.
    /// Every reference below except <see cref="Tracks"/> is a <c>UnityEngine.Object</c>. When the
    /// engine destroys one, the managed wrapper does NOT become a null reference: it stays alive,
    /// still reachable, and only the overloaded <c>==</c> operator reports it as null.
    /// Consequences that this file relies on deliberately:
    ///   - <c>Ai == null</c> is the correct liveness test and is used as such (see <see cref="Alive"/>).
    ///   - <c>Ai is null</c>, <c>ReferenceEquals(Ai, null)</c> and <c>Ai?.Foo()</c> all BYPASS the
    ///     operator and will happily dereference a destroyed object. None of the three appears in
    ///     this file or in <see cref="CreatureRegistry"/>, and none should be added.
    ///   - Holding a destroyed wrapper keeps it alive for as long as this record lives, which is
    ///     the leak shape brain survey §4.7 found in v1's <c>Dictionary&lt;Character, ...&gt;</c>.
    ///     That is why the registry's periodic sweep, not luck, is what drops these records, and
    ///     why <see cref="Retire"/> exists.
    ///
    /// LIFETIME OF A REFERENCE TO THIS OBJECT. A <see cref="CreatureState"/> handed out by
    /// <see cref="CreatureRegistry"/> is good for the rest of the current frame. Do not cache one
    /// across frames: hold the <see cref="BaseAI"/> and look it up again. Once
    /// <see cref="Retired"/> is true the record is a corpse - <see cref="Tracks"/> has gone back to
    /// the pool and <see cref="Drivable"/> answers false forever.
    ///
    /// NOT POOLED, ON PURPOSE. Everything else on the per-frame path is recycled through
    /// <see cref="Pools"/>; this is not, and the asymmetry is deliberate. Creature registration is
    /// event-driven (spawns, deaths, zone loads), not per-frame, so the garbage is a few hundred
    /// bytes a second at worst - while recycling a record that patch code holds a reference to
    /// would turn every missed liveness check into one creature silently reading another
    /// creature's detection state. That is a silent-corruption bug class in exchange for an
    /// allocation nobody would ever notice.
    /// </summary>
    public sealed class CreatureState
    {
        // =============================================================================
        // CACHED COMPONENTS - resolved exactly once, at registration
        // =============================================================================

        /// <summary>The AI component this record was built from. Never null at construction.</summary>
        public readonly BaseAI Ai;

        /// <summary>
        /// The same object as <see cref="Ai"/>, typed. <c>MonsterAI</c> derives from
        /// <c>BaseAI</c> (decompile L5623), so this is a cast, not a component lookup - the
        /// registry never pays a <c>GetComponent</c> for it.
        ///
        /// NULL FOR AN ANIMAL, AS OF 2.0.1. Until then the registry refused to build a record for
        /// anything that was not a <c>MonsterAI</c>, so this was non-null by construction and a
        /// consumer could dereference it without thinking. It cannot any more. Ask
        /// <see cref="SupportsTargeting"/> rather than null-testing this by hand, so that "there
        /// is no target slot on this creature" and "the target slot could not be read" stay
        /// different answers - conflating them is what would pin an animal at Alerted forever.
        /// </summary>
        public readonly MonsterAI Monster;

        /// <summary>
        /// The same object as <see cref="Ai"/> typed as <c>AnimalAI</c>, or null. Exactly one of
        /// this and <see cref="Monster"/> is non-null for a vanilla creature; a third-party
        /// <c>BaseAI</c> subclass leaves both null and is driven by sensing alone.
        ///
        /// <c>AnimalAI</c> (decompile L3715) is 95 lines and holds a private
        /// <c>Character m_target</c> plus an <c>m_inDangerTimer</c> that its own
        /// <c>SetAlerted</c> override zeroes. It has no <c>m_targetCreature</c>, does not
        /// override <c>GetTargetCreature()</c> - so it inherits <c>BaseAI</c>'s <c>return
        /// null</c> - and has no sleep, no taming hook and no group behaviour.
        /// </summary>
        public readonly AnimalAI Animal;

        /// <summary>
        /// Whether this creature has a vanilla target-creature slot SoM can read and write.
        ///
        /// THIS IS THE QUESTION, NOT "is it a MonsterAI". Four things in the act layer are
        /// meaningless without a target slot - reading the current target, handing one over,
        /// releasing one, and the alert driver's "vanilla still wants this fight" restraint - and
        /// every one of them must SKIP for an animal rather than fail. A failure answer would be
        /// read as "unreadable", which the alert driver treats as "assume it has a target", which
        /// blocks every de-alert. An animal would then be alerted by SoM and never released by
        /// it: permanently more perception than vanilla, which is exactly what cross-cutting
        /// rule 8 forbids.
        /// </summary>
        public bool SupportsTargeting => Monster != null;

        /// <summary>
        /// The creature's <c>Character</c>. Taken from the publicized <c>BaseAI.m_character</c>,
        /// which vanilla assigns in <c>BaseAI.Awake</c> (decompile L4068) - i.e. before the
        /// creature can ever appear in <c>BaseAI.BaseAIInstances</c>, which is populated in
        /// <c>OnEnable</c> and therefore always after <c>Awake</c>.
        /// </summary>
        public readonly Character Creature;

        /// <summary>
        /// <see cref="Creature"/> as a <c>Humanoid</c>, or null for creatures that are not one.
        /// A cast of the same object, following vanilla's own idiom at <c>MonsterAI.Start</c>
        /// (decompile L5790). Null is normal - most animals are plain <c>Character</c>s.
        /// </summary>
        public readonly Humanoid AsHumanoid;

        /// <summary>
        /// The networking view. This is the handle <see cref="StealthExemption"/> and the
        /// replication layer read through instead of calling <c>GetComponent</c>.
        /// </summary>
        public readonly ZNetView View;

        /// <summary>
        /// The creature's transform, cached because <c>Component.transform</c> is a native call
        /// and the scheduler reads a position for every registered creature every pass. Reading
        /// <c>Ai.transform</c> on a destroyed object throws <c>MissingReferenceException</c>;
        /// reading this field does not, which is why the liveness check can be done on the cached
        /// value rather than by catching an exception.
        /// </summary>
        public readonly Transform Tf;

        /// <summary>
        /// <c>GetInstanceID()</c> captured at registration. Kept as a value so it stays readable
        /// after the object is destroyed - it is the stable id for debug lines and for the
        /// deterministic scheduling phase below, and it must never be used as a network identity
        /// (it is process-local and changes on every re-instantiate; brain survey §6.2).
        /// </summary>
        public readonly int InstanceId;

        // =============================================================================
        // PER-PLAYER MEMORY
        // =============================================================================

        /// <summary>
        /// This creature's memory of every player it is tracking. Rented from
        /// <see cref="Pools"/> at registration and returned by <see cref="Retire"/>; null
        /// afterwards. Never <c>new TrackTable()</c> one of these per creature - the
        /// <c>Track[]</c> is the one genuinely chunky allocation in this record and creature
        /// turnover is continuous.
        /// </summary>
        public TrackTable Tracks { get; private set; }

        // =============================================================================
        // LIFETIME
        // =============================================================================

        /// <summary>True once the registry has dropped this record. A retired record never
        /// becomes live again; the creature gets a fresh one if it is re-registered.</summary>
        public bool Retired { get; private set; }

        /// <summary><c>Time.time</c> at registration. Debug and diagnostics only.</summary>
        public readonly float RegisteredTime;

        // =============================================================================
        // OWNERSHIP
        // =============================================================================

        /// <summary>
        /// Whether this peer owned the creature at the last registry validation. SoM simulates
        /// only what it owns: in Valheim the owning client runs the AI, so a second peer holding
        /// an opinion about the same creature is two brains on one body.
        /// </summary>
        public bool IsOwner;

        /// <summary>
        /// <c>Time.time</c> of the last validation that found this peer owning the creature.
        /// <c>ZDOMan.ReleaseNearbyZDOS</c> reassigns ownership on a ~2 s cadence as players move,
        /// so ownership genuinely flaps for a creature sitting between two players. The registry
        /// uses this to hold a briefly-disowned creature rather than tearing its tracks down and
        /// rebuilding them every couple of seconds.
        /// </summary>
        public float LastOwnedTime;

        // =============================================================================
        // EXEMPTION - the cached, periodically re-read copy
        // =============================================================================

        /// <summary>
        /// Seconds between re-reads of the <c>SoMStealthExempt</c> flag.
        ///
        /// WHY IT IS RE-READ AT ALL. The flag is not a spawn-time constant. MistsofAvalor stamps
        /// it from three separate sites, one of which is an explicit repair pass that re-stamps
        /// creatures whose <c>Character.Awake</c> ran before their <c>ZNetView</c> was ready, and
        /// it re-asserts on a ~0.2 s timer. DvergrAllies writes it - including an explicit
        /// <c>0</c> - from a <c>SetTamed</c> postfix, i.e. at arbitrary times during play
        /// (interop survey §1.1). A value read once at registration would be wrong for every
        /// creature that lost the spawn race, permanently, and wrong for every Dvergr that changed
        /// allegiance.
        ///
        /// WHY ONE SECOND. It has to be shorter than any interval a player would notice and longer
        /// than anything that could show up in a profile. The cost is one ZDO int lookup against a
        /// pre-hashed key (~20 ns) per creature per second: at the 200-creature design ceiling that
        /// is about 4 microseconds per second, which is noise. Against MistsofAvalor's 0.2 s
        /// re-assert it means SoM converges on a sibling's decision within ~1.2 s worst case,
        /// comfortably inside the ~2 s ownership-handover cadence that would re-home the creature
        /// anyway. Going faster buys nothing observable; going slower starts to be visible as a
        /// creature that keeps hunting for a second after another mod told it to stop.
        /// </summary>
        public const float ExemptRecheckInterval = 1f;

        /// <summary>
        /// Cached answer to "does this creature carry <c>SoMStealthExempt == 1</c>". This is what
        /// SoM's own hot paths gate on. <see cref="StealthExemption.IsExempt(Character)"/> does
        /// NOT read this - a sibling mod verifying that its own stamp round-tripped must see the
        /// live ZDO, not a value up to a second old.
        /// </summary>
        public bool IsExempt;

        /// <summary><c>Time.time</c> of the last successful exemption read.</summary>
        public float ExemptCheckedTime;

        // =============================================================================
        // RESOLVED DIRECTIVES (SoMKeys tier 1)
        // =============================================================================
        //
        // These are the resolved values, not the raw ZDO reads: the directive resolver owns
        // precedence, clamping and the "malformed input is reported, never guessed" rule, and
        // pushes its answer here through ApplyDirectives. They are stored as loose primitives
        // rather than as a struct so that this file has no compile-time dependency on the
        // interop layer and so that a creature is correctly described - as "no opinion on
        // anything" - before that layer exists at all. Every default below is exactly that:
        // absent key == SoM behaves normally.

        /// <summary><c>SoM_ForceAlert</c>: hold this creature at Alerted or above regardless of
        /// what its tracks say. False = no opinion.</summary>
        public bool DirForceAlert;

        /// <summary>
        /// <c>SoM_IgnoreLoS</c>: skip the line-of-sight cast for this creature.
        ///
        /// This is the ONLY sanctioned way to bypass LOS (cross-cutting rule 1). Nothing may infer
        /// it from a track being Alerted - vanilla's <c>alerted</c> flag gates the FOV cone and
        /// nothing else, and inferring a skip latches the creature into seeing through walls
        /// forever, because the stale "true" pins detection, which pins the state, which keeps the
        /// cast skipped.
        /// </summary>
        public bool DirIgnoreLoS;

        /// <summary><c>SoM_SenseRangeMul</c>: multiplier on this creature's effective sense
        /// ranges. 1 = unchanged, and 1 is also what an absent or nonsensical key resolves to.</summary>
        public float DirSenseRangeMul = 1f;

        /// <summary><c>SoM_Profile</c>: the named directive bundle this creature asked for, or
        /// the empty string for none. Kept as the raw resolved name so <c>Describe()</c> can echo
        /// what the ZDO actually said.</summary>
        public string DirProfile = "";

        /// <summary><c>Time.time</c> of the last directive resolution.</summary>
        public float DirectivesCheckedTime;

        /// <summary>
        /// Seconds between directive re-resolutions. Same interval and the same reasoning as
        /// <see cref="ExemptRecheckInterval"/>: the keys are written by other mods at arbitrary
        /// times, so they are polled, and deliberately NOT cached against
        /// <c>ZDO.DataRevision</c> - cross-cutting rule 5, because the revision churns on every
        /// position change for any moving owned creature, so a revision-keyed cache never hits for
        /// exactly the creatures that matter.
        /// </summary>
        public const float DirectiveRecheckInterval = 1f;

        // =============================================================================
        // REPLICATION - the digest delta gate (WP-8)
        // =============================================================================

        /// <summary>
        /// The highest per-track detection value that was last written into this creature's
        /// replicated digest.
        ///
        /// WHY IT IS REMEMBERED HERE RATHER THAN READ BACK OFF THE ZDO. The publish gate is
        /// "detection moved by at least delta since the last publish", and it exists because
        /// <c>ZDO.Serialize</c> resends the WHOLE field set on every revision bump - so a chatty
        /// digest makes a stationary creature, which otherwise has no revision source at all,
        /// generate full-ZDO resends that vanilla would never make. Reading the previous value
        /// back out of the ZDO to compare would mean decoding the digest every tick to decide
        /// whether to encode it, which is the cost the gate exists to avoid.
        ///
        /// Seeded to -1, a value no clamped detection can hold, so the first evaluation always
        /// publishes and a creature is never left with no digest at all.
        /// </summary>
        public float PublishedDetection = -1f;

        /// <summary>The alertness rung last published. A state change publishes regardless of the
        /// detection delta - the rung is the coarse, player-visible fact and must not wait.</summary>
        public VanillaAlertness PublishedState;

        /// <summary><c>Time.time</c> of the last digest write, for the heartbeat that republishes
        /// a long-unchanged creature after an ownership handover.</summary>
        public float LastPublishTime;

        /// <summary>
        /// Whether <c>SoM_Ack</c> has been written for this creature by this peer. The ack is a
        /// read-compare-write done once, not per tick: it is a consumer's reflection-free proof
        /// that SoM reached and resolved the creature (interop survey §5.6.1), and re-writing an
        /// unchanged value would bump the data revision for no reason.
        /// </summary>
        public bool AckWritten;

        // =============================================================================
        // SCHEDULER BOOKKEEPING
        // =============================================================================

        /// <summary><c>Time.time</c> of the last full evaluation of this creature.</summary>
        public float LastEvalTime;

        /// <summary>The earliest <c>Time.time</c> at which this creature should be evaluated
        /// again. The scheduler writes it from the tier; the registry never touches it.</summary>
        public float NextEvalTime;

        /// <summary>The distance tier this creature was last placed in. Meaning is the
        /// scheduler's; the registry only carries it.</summary>
        public int Tier;

        /// <summary>
        /// Squared distance to the nearest tracked player at the last pass, and that player's
        /// <c>Player.GetPlayerID()</c>. Squared because the tier comparison does not need the
        /// square root, and v1 paid for one per creature per frame
        /// (<c>StealthOvermind.cs:64</c>). Nearest PLAYER, never <c>Player.m_localPlayer</c> -
        /// tiering by the local player is the defect that makes the whole mod single-player-shaped.
        /// </summary>
        public float NearestPlayerDistSq = float.MaxValue;

        /// <summary>The <c>long</c> identity of that nearest player, or 0 for none. Never a
        /// ZDOID (cross-cutting rule 4).</summary>
        public long NearestPlayerId;

        // =============================================================================
        // ALERT DRIVER (WP-7)
        // =============================================================================

        /// <summary>
        /// The last alert value SoM drove into vanilla, and when. These live here rather than in
        /// a dictionary owned by the alert driver for one specific reason: a
        /// <c>Dictionary&lt;BaseAI, float&gt;</c> holds a strong managed reference to every
        /// creature it has ever seen and is pruned only by whatever remembers to prune it, which
        /// is precisely the leak brain survey §4.7 documents in v1. Two fields on a record whose
        /// lifetime is already managed cost nothing and cannot leak.
        /// </summary>
        public bool DrivenAlert;

        /// <summary><c>Time.time</c> of the last <c>Alert()</c>/<c>SetAlerted()</c> call SoM
        /// made for this creature, for debouncing.</summary>
        public float LastAlertDriveTime;

        /// <summary>
        /// The last decision the brain reached about this creature, reduced to the fields the act
        /// layer replays, waiting for vanilla's next AI tick to consume it.
        ///
        /// It is a FIELD and not a property, because the act layer takes it by <c>ref</c> - a
        /// property would hand out a copy and every write to it would be discarded silently.
        ///
        /// It is here, inline, for the same reason as the two alert fields above: the alternative
        /// is a side table keyed by instance id, which holds a strong reference to every creature
        /// it has ever seen and is pruned only by whatever remembers to prune it. See
        /// <see cref="StealthIntent"/> for why the decision cannot simply be passed straight
        /// through, and for what is deliberately not carried on it.
        /// </summary>
        public StealthIntent Intent;

        /// <summary>
        /// Whether SoM has already appended its handler to this creature's
        /// <c>Character.m_onDamaged</c>.
        ///
        /// The subscription is reached from two places - the <c>BaseAI.Awake</c> postfix and the
        /// registry's discovery sweep, whichever finds the creature first - and
        /// <c>Delegate.Combine</c> is happy to add the same handler twice. Two subscriptions means
        /// every hit applied twice, which for an idempotent floor-and-clamp is invisible in testing
        /// and wrong in principle. The flag is on the record because the record's lifetime is the
        /// subscription's lifetime: both die with the creature.
        /// </summary>
        public bool DamageHooked;

        /// <summary>
        /// The ally-call deadline, owned by <see cref="GroupEvaluator"/>.
        ///
        /// It lives HERE, per creature, rather than on a Track, and that is the whole point of it.
        /// A creature is evaluated once per TRACKED PLAYER per pass, so per-track group state would
        /// let a creature standing near four players call for help four times as often as one
        /// standing near one - an aggression difference produced by how many people are in the
        /// area rather than by anything the design intended. One deadline per creature is
        /// idempotent: whichever track reaches the gate first fires and pushes it out, and the
        /// remaining tracks in that same pass find it closed.
        ///
        /// On the record rather than in a dictionary keyed by instance id for the same reason the
        /// two alert fields above are: a side table outlives the creature unless something
        /// remembers to clean it up, and this record's lifetime is already managed.
        /// </summary>
        public GroupMemory Group;

        // A deterministic 0..1 offset derived from the instance id. Used to fan the periodic
        // re-reads out across the interval so that a zone load registering a batch of creatures in
        // one tick does not make all of them re-read their ZDO on the same later frame. Derived
        // rather than randomised so a given creature's phase is reproducible in a bug report.
        private readonly float _phase;

        private bool _exemptEverRead;

        // =============================================================================
        // CONSTRUCTION
        // =============================================================================

        /// <summary>
        /// Builds the record and rents its track table. The registry is the only caller; it has
        /// already established that every argument is alive, that the view is valid and that this
        /// peer owns the creature.
        /// </summary>
        internal CreatureState(BaseAI ai, MonsterAI monster, AnimalAI animal, Character creature,
                               ZNetView view, float now)
        {
            Ai = ai;
            Monster = monster;
            Animal = animal;
            Creature = creature;
            View = view;

            // Casts of objects already in hand, not component lookups.
            AsHumanoid = creature as Humanoid;

            // Read once, here, while the object is known to be alive.
            Tf = ai.transform;
            InstanceId = ai.GetInstanceID();

            Tracks = Pools.RentTrackTable();

            RegisteredTime = now;
            LastEvalTime = now;
            NextEvalTime = now;
            LastOwnedTime = now;
            IsOwner = true;

            // 1024 rather than a prime: instance ids are allocated in runs, so the low bits are
            // exactly the part that differs between creatures spawned together, which is the case
            // this is fanning out.
            _phase = (InstanceId & 1023) / 1024f;

            // Read the flag immediately. A creature another mod stamped at spawn must be seen as
            // exempt on the very first evaluation, not up to a second later - the whole point of
            // the flag is that SoM never touches the creature.
            ExemptCheckedTime = float.NegativeInfinity;
            RefreshExemption(now);

            DirectivesCheckedTime = float.NegativeInfinity;
        }

        // =============================================================================
        // LIVENESS
        // =============================================================================

        /// <summary>
        /// Whether every cached Unity reference still points at a live object.
        ///
        /// The three checks are not redundant. A creature can be destroyed as a whole (all three
        /// go), or the AI component alone can be destroyed by a mod while the Character survives,
        /// or - for a pooled/re-parented prefab - the transform can be swapped. Each of the three
        /// is dereferenced on a hot path by some part of SoM, so each is checked here, once, in
        /// the one place that decides whether the record may be used at all.
        ///
        /// <see cref="View"/> is deliberately not part of this: a creature can be alive with a
        /// momentarily invalid ZNetView (mid-handover), which is a different question with a
        /// different answer. That one is <see cref="ViewValid"/>.
        /// </summary>
        public bool Alive => Ai != null && Creature != null && Tf != null;

        /// <summary>Whether the ZNetView is present and carries a valid ZDO. Split from
        /// <see cref="Alive"/> because an invalid view is transient and an unalive object is
        /// not.</summary>
        public bool ViewValid => View != null && View.IsValid();

        /// <summary>
        /// The creature's ZDO, or null when there is nothing readable. Null is a normal answer
        /// during an ownership handover, not an error.
        /// </summary>
        public ZDO Zdo => ViewValid ? View.GetZDO() : null;

        /// <summary>
        /// The single question every consumer should ask before acting on this record: may SoM
        /// hold an opinion about this creature right now?
        ///
        /// It is one property rather than a checklist at every call site because v1 spread the
        /// equivalent checks across seven patches and two of them were missing the exemption test
        /// entirely (interop survey §1.1), so exempt creatures had their awareness mutated on
        /// damage. A consumer that forgets one condition of a checklist gets a subtly wrong answer;
        /// a consumer that forgets to call this gets a loud one.
        /// </summary>
        public bool Drivable =>
            !Retired && IsOwner && !IsExempt && Tracks != null && Alive && ViewValid;

        // =============================================================================
        // PERIODIC RE-READS
        // =============================================================================

        /// <summary>
        /// Re-reads <c>SoMStealthExempt</c> if <see cref="ExemptRecheckInterval"/> has elapsed.
        /// Returns true if a read actually happened.
        ///
        /// Self-gating, so calling it more often than the interval is free and callers do not have
        /// to agree on a cadence: both the registry's validation sweep and the scheduler's
        /// per-creature pass call it, and whichever gets there first pays.
        ///
        /// When the ZDO is momentarily unreadable the timestamp is NOT stamped, so the next call
        /// retries immediately instead of waiting out a full interval on a creature whose view was
        /// invalid for one frame. The previously known value is kept rather than cleared - losing
        /// the ZDO is not evidence that a sibling mod changed its mind.
        /// </summary>
        public bool RefreshExemption(float now)
        {
            if (now - ExemptCheckedTime < ExemptRecheckInterval) return false;

            ZDO zdo = Zdo;
            if (zdo == null) return false;

            IsExempt = zdo.GetInt(SoMKeys.ExemptHash, 0) == 1;

            // Back-date the first stamp by the phase so a batch of creatures registered in one
            // tick spreads its subsequent re-reads across the interval instead of stacking them
            // all on one later frame. Only the first stamp is offset; after that the cadence is
            // clean and the creatures stay fanned out.
            if (_exemptEverRead) ExemptCheckedTime = now;
            else
            {
                _exemptEverRead = true;
                ExemptCheckedTime = now - _phase * ExemptRecheckInterval;
            }

            return true;
        }

        /// <summary>
        /// Whether the directive resolver should run for this creature. The resolver lives in the
        /// interop layer; this record only owns the cadence and the resolved values.
        /// </summary>
        public bool DirectivesStale(float now) =>
            now - DirectivesCheckedTime >= DirectiveRecheckInterval;

        /// <summary>
        /// Stores a resolved directive set and stamps the check time. Called by the directive
        /// resolver and by nobody else - these fields are an output, and two writers on one
        /// resolved value is how a "single resolver" invariant quietly becomes two
        /// implementations (interop survey §5.6.5).
        ///
        /// <paramref name="senseRangeMul"/> is guarded here as well as at the resolver because a
        /// zero or negative multiplier would collapse every sense range to nothing - more stealth
        /// than the mod is allowed to grant - and a NaN would poison every comparison downstream
        /// silently, since every comparison against NaN is false.
        /// </summary>
        public void ApplyDirectives(bool forceAlert, bool ignoreLoS, float senseRangeMul, string profile, float now)
        {
            DirForceAlert = forceAlert;
            DirIgnoreLoS = ignoreLoS;
            DirSenseRangeMul = (senseRangeMul > 0f && senseRangeMul < float.PositiveInfinity)
                ? senseRangeMul
                : 1f;
            DirProfile = profile ?? "";
            DirectivesCheckedTime = now;
        }

        /// <summary>
        /// Resets every directive to "no opinion" and stamps the check time. This is what the
        /// resolver calls for the overwhelming majority of creatures - the ones carrying no SoM
        /// keys at all - so it is a distinct entry point rather than a call to
        /// <see cref="ApplyDirectives"/> with default arguments, which would read as an accident
        /// at the call site.
        /// </summary>
        public void ClearDirectives(float now)
        {
            DirForceAlert = false;
            DirIgnoreLoS = false;
            DirSenseRangeMul = 1f;
            DirProfile = "";
            DirectivesCheckedTime = now;
        }

        // =============================================================================
        // TEARDOWN
        // =============================================================================

        /// <summary>
        /// Ends this record's life and returns its track table to the pool. Idempotent, because
        /// the registry can reach a record from a sweep and from an explicit
        /// <c>Unregister</c> in the same frame, and a double return would put one table in the
        /// free list twice - after which two creatures would silently share one table.
        ///
        /// The cached Unity references are deliberately NOT nulled. They are what the registry
        /// keys its dictionaries on, so it needs them intact to complete the removal, and a
        /// destroyed Unity object is still a well-behaved dictionary key (its hash is the instance
        /// id and two distinct destroyed objects still compare unequal). The record is unreachable
        /// the moment the registry drops it, so nothing is pinned beyond that point.
        /// </summary>
        internal void Retire()
        {
            if (Retired) return;
            Retired = true;

            TrackTable table = Tracks;
            Tracks = null;
            Pools.ReturnTrackTable(ref table);
        }

        /// <summary>
        /// A short, stable description for logs. Allocates - call it from debug paths only.
        /// Uses the cached <see cref="InstanceId"/> rather than <c>Object.name</c>, which is a
        /// native marshal that allocates a fresh string every read and would still be doing so
        /// after the object was destroyed.
        /// </summary>
        public override string ToString()
        {
            string prefab = Ai != null ? Ai.gameObject.name : "<destroyed>";
            return $"{prefab}#{InstanceId}[owner={IsOwner} exempt={IsExempt} tracks={(Tracks != null ? Tracks.Count : -1)}]";
        }
    }
}
