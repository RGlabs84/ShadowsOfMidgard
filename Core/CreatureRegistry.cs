using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// The set of creatures Shadows of Midgard is currently simulating, and the only thing that
    /// decides what is in it.
    ///
    /// LIFETIME AUTHORITY IS THE SWEEP. Membership is established and revoked by a periodic,
    /// incremental sweep over vanilla's own creature roster and over this registry's own contents.
    /// <see cref="Register"/> and <see cref="Unregister"/> exist so that a later patch package can
    /// shave the latency off a spawn or a despawn, but they are an OPTIMISATION and never the
    /// authority: everything below is correct if neither is ever called, and nothing below assumes
    /// they were called in matched pairs. That is deliberate. A registry whose correctness depends
    /// on two Harmony patches firing is a registry that leaks the first time another mod's prefix
    /// returns false, the first time a patch fails to install on a new game build, and the first
    /// time a creature is destroyed by a code path nobody thought to patch - and the symptom is
    /// a dictionary that grows all session while pinning destroyed Unity wrappers, which is
    /// exactly what brain survey §4.7 documents happening in v1.
    ///
    /// WHERE THE ROSTER COMES FROM, AND A CORRECTION TO THE BRIEF. The sweep reads
    /// <c>BaseAI.BaseAIInstances</c>. Verified against the decompile: it is
    /// <c>public static List&lt;BaseAI&gt; BaseAIInstances { get; }</c>, and it is added to in
    /// <c>BaseAI.OnEnable</c> and removed from in <c>BaseAI.OnDisable</c> - NOT in
    /// <c>Awake</c>/<c>OnDestroy</c>. The Awake/OnDestroy pair maintains a different, private list
    /// (<c>m_instances</c>, exposed as <c>BaseAI.GetAllInstances()</c>), which is why that one
    /// still contains disabled AIs and this one does not. Any latency-optimisation patch written
    /// against this class must therefore target <c>OnEnable</c>/<c>OnDisable</c> if it wants to
    /// mirror <c>BaseAIInstances</c> membership.
    ///
    /// The practical consequence for this file is a good one: <c>OnEnable</c> always runs after
    /// <c>Awake</c> for the same component, so anything appearing in <c>BaseAIInstances</c> has
    /// already had <c>BaseAI.Awake</c> assign <c>m_nview</c> and <c>m_character</c>
    /// (decompile L4066-4070). Those publicized fields are read directly, and the registry pays no
    /// <c>GetComponent</c> at all in the normal case.
    ///
    /// COST. Steady state is allocation-free: two integer cursors, two dictionaries and a list,
    /// none of which is rebuilt. The only allocation is one <see cref="CreatureState"/> per newly
    /// registered creature, which is event-driven rather than per-frame. v1 rebuilt a
    /// <c>List&lt;EvaluatedCharacter&gt;</c> from scratch every frame and allocated a class per
    /// tracked creature inside it (<c>StealthOvermind.cs:78</c>), which was ~38 KB/s on its own.
    ///
    /// THREADING. Main thread only. It touches Unity objects and <see cref="Pools"/>, neither of
    /// which is thread-safe.
    /// </summary>
    public static class CreatureRegistry
    {
        // =============================================================================
        // TUNING
        // =============================================================================

        /// <summary>
        /// Target seconds for one full pass over <c>BaseAI.BaseAIInstances</c>. This is the worst
        /// case latency for noticing a creature SoM should be driving, when the Awake-side
        /// optimisation is absent or did not fire. Two seconds is chosen against vanilla's own
        /// clock: <c>MonsterAI.UpdateTarget</c> re-runs <c>FindEnemy</c> every 2 s with a player
        /// within 50 m, so a creature discovered within one sweep period is discovered before it
        /// has had a second chance to acquire a target.
        /// </summary>
        public const float DiscoverySweepPeriod = 2f;

        /// <summary>
        /// Target seconds for one full pass over the registry's own contents, checking liveness
        /// and ownership. Matched to <see cref="DiscoverySweepPeriod"/> so that a creature which
        /// stops qualifying and starts qualifying again cannot oscillate faster than it can be
        /// re-discovered.
        /// </summary>
        public const float ValidationSweepPeriod = 2f;

        /// <summary>
        /// How long a creature may stay registered after this peer stops owning it.
        ///
        /// WHY THERE IS A GRACE PERIOD AT ALL. <c>ZDOMan.ReleaseNearbyZDOS</c> reassigns creature
        /// ownership to the nearest peer on a ~2 s cadence, so a creature standing between two
        /// players genuinely flaps between owners. Dropping the record on the first non-owning
        /// validation would return its track table to the pool and rebuild it seconds later,
        /// throwing away every player's detection level each time - a creature that forgets who it
        /// is chasing twice a minute because two players are standing near it.
        ///
        /// WHY EIGHT SECONDS. Long enough to absorb several handover cycles, and comfortably
        /// longer than the 4 s search / 8 s give-up horizon the brain works on, so a creature that
        /// comes back is not carrying memory the brain would have discarded anyway. Short enough
        /// that a creature genuinely handed to a distant player is released well before its record
        /// costs anything. A creature that is not owned is never simulated during the grace - see
        /// <see cref="CreatureState.Drivable"/> - it is only remembered.
        /// </summary>
        public const float OwnershipGraceSeconds = 8f;

        /// <summary>
        /// Tracks untouched for this long are dropped by the validation sweep.
        ///
        /// This is the reclaim path <see cref="TrackTable.PruneStale"/> exists for. Without it the
        /// only way a track leaves a table is eviction pressure, so a creature that once met ten
        /// players holds all ten forever - including players who logged out - and the next arrival
        /// immediately evicts somebody. Sixty seconds is far outside any behavioural horizon
        /// (the longest is <c>GiveUpTime</c>, 8 s by default), so pruning can never be mistaken for
        /// a gameplay effect; it is purely housekeeping.
        /// </summary>
        public const float TrackPruneAge = 60f;

        // Bounds on the per-tick work. The minimum guarantees forward progress even at a dt of
        // zero; the maximum bounds the cost of a single hitched frame, since a 0.5 s dt would
        // otherwise ask for a quarter of the whole roster in one go.
        private const int MinVisitsPerTick = 1;
        private const int MaxVisitsPerTick = 64;

        // The largest dt the budget maths will honour. A longer real gap (alt-tab, level load)
        // is clamped rather than repaid, because repaying it produces exactly the spike the
        // amortisation exists to prevent.
        private const float MaxTickDelta = 0.5f;

        // =============================================================================
        // STORAGE
        // =============================================================================

        /// <summary>
        /// Identity comparer for Unity object keys.
        ///
        /// TWO REASONS THIS IS NOT <c>EqualityComparer&lt;T&gt;.Default</c>.
        ///
        /// 1. Correctness. The default comparer routes through
        ///    <c>UnityEngine.Object.Equals</c>, which implements the "a destroyed object equals
        ///    null" fiction. A registry wants exact component identity and nothing else; the
        ///    fiction is only ever a way to lose an entry.
        /// 2. Cost. That same path can reach <c>IsNativeObjectAlive</c>, a native transition, on a
        ///    lookup that <see cref="StealthExemption"/> performs from patch bodies running at
        ///    20 Hz per creature. <c>ReferenceEquals</c> is a pointer compare.
        ///
        /// THE TRAP IN <c>GetHashCode</c>, WRITTEN OUT BECAUSE IT IS SILENT AND FATAL. The null
        /// test MUST be <c>ReferenceEquals(o, null)</c>. Writing <c>o == null</c> would invoke
        /// Unity's overload, which answers true for a DESTROYED object - so an entry inserted
        /// under hash <c>m_InstanceID</c> would start hashing to 0 the moment its GameObject was
        /// destroyed, land in a different bucket, and become unremovable. The registry would then
        /// leak the one kind of entry it exists to reclaim, and every symptom would appear
        /// somewhere else. <c>Object.GetHashCode()</c> itself is safe on a destroyed object: it
        /// returns the managed <c>m_InstanceID</c> field and never touches the native side.
        /// </summary>
        private sealed class UnityRefComparer<T> : IEqualityComparer<T> where T : UnityEngine.Object
        {
            public static readonly UnityRefComparer<T> Instance = new UnityRefComparer<T>();

            public bool Equals(T a, T b) => ReferenceEquals(a, b);

            public int GetHashCode(T o) => ReferenceEquals(o, null) ? 0 : o.GetHashCode();
        }

        private static readonly Dictionary<BaseAI, CreatureState> _byAi =
            new Dictionary<BaseAI, CreatureState>(128, UnityRefComparer<BaseAI>.Instance);

        private static readonly Dictionary<Character, CreatureState> _byCharacter =
            new Dictionary<Character, CreatureState>(128, UnityRefComparer<Character>.Instance);

        // The iteration order the scheduler walks. Append-on-register, ordered-remove-on-drop.
        private static readonly List<CreatureState> _ordered = new List<CreatureState>(128);

        private static int _discoveryCursor;
        private static int _validationCursor;
        private static float _lastTickTime = -1f;

        private static int _structuralVersion;
        private static bool _reportedSweepFailure;

        // 0 = not yet resolved, 1 = BaseAI.BaseAIInstances, 2 = BaseAI.GetAllInstances(), 3 = none.
        private static int _rosterRung;
        private static bool _rosterIncludesDisabled;

        // =============================================================================
        // PUBLIC READ SURFACE
        // =============================================================================

        /// <summary>Number of registered creatures. Valid indices for <see cref="At"/> are
        /// <c>[0, Count)</c>.</summary>
        public static int Count => _ordered.Count;

        /// <summary>
        /// The registered creature at <paramref name="index"/>, for allocation-free iteration:
        /// <c>for (int i = 0; i &lt; CreatureRegistry.Count; i++) { CreatureState s = CreatureRegistry.At(i); }</c>
        ///
        /// Deliberately not an <c>IEnumerable</c>: a <c>foreach</c> over an interface boxes the
        /// enumerator, on a path the scheduler walks every frame.
        ///
        /// ORDER IS STABLE, WITH ONE CAVEAT THE SCHEDULER MUST KNOW ABOUT. Registration appends,
        /// and removal shifts the tail down by one rather than swapping the last element into the
        /// hole - so relative order never changes, which is what a cursor-based scheduler needs.
        /// But a removal at an index below a carried cursor does renumber everything after it, so
        /// a cursor held across frames can skip exactly one entry per removal. That is harmless
        /// (the entry is visited on the next lap) and it is why <see cref="StructuralVersion"/>
        /// exists: a scheduler that cares can watch it and reset. What a cursor must NEVER do is
        /// treat an index as a handle to a particular creature - the same rule, and the same
        /// reason, as <see cref="TrackTable"/>'s slot indices.
        /// </summary>
        public static CreatureState At(int index) => _ordered[index];

        /// <summary>Bumped on every registration and every drop. A scheduler carrying an index
        /// across frames can compare it to detect that the numbering moved.</summary>
        public static int StructuralVersion => _structuralVersion;

        /// <summary>Total registrations this session, for diagnostics.</summary>
        public static int RegisteredTotal { get; private set; }

        /// <summary>Total drops this session, for diagnostics. A healthy session has this rising
        /// roughly in step with <see cref="RegisteredTotal"/>; a gap that only ever widens is a
        /// leak.</summary>
        public static int DroppedTotal { get; private set; }

        /// <summary>The record for this AI, or false when SoM is not driving it. "Not registered"
        /// is a complete answer and means "no opinion" (cross-cutting rule 9) - it is how a patch
        /// body decides to let vanilla run.</summary>
        public static bool TryGet(BaseAI ai, out CreatureState state)
        {
            if (ReferenceEquals(ai, null))
            {
                state = null;
                return false;
            }

            return _byAi.TryGetValue(ai, out state);
        }

        /// <summary>The record for this Character, or false. Same contract as the
        /// <see cref="BaseAI"/> overload.</summary>
        public static bool TryGet(Character c, out CreatureState state)
        {
            if (ReferenceEquals(c, null))
            {
                state = null;
                return false;
            }

            return _byCharacter.TryGetValue(c, out state);
        }

        // =============================================================================
        // OWNERSHIP
        // =============================================================================

        /// <summary>
        /// v1's <c>AIAuthority.IsAuthoritative</c>, ported verbatim in behaviour, including the
        /// server fallback.
        ///
        /// WHY THE FALLBACK IS KEPT AND WHY IT CANNOT DO ANY HARM HERE. When there is no
        /// <c>ZNetView</c> at all this answers "the server is authoritative". The brain survey
        /// (§3.3) argues that branch is wrong for a dedicated server, which holds no creature
        /// instances near players in the first place, and that it should simply be <c>false</c>.
        /// That argument is sound, but this is public v1 surface with call sites outside this
        /// assembly, and quietly inverting an exported answer is worse than an unreachable branch.
        /// So the port is faithful, and the registry does NOT use it: registration goes through
        /// <see cref="IsOwnedByThisPeer"/>, which requires a present and valid <c>ZNetView</c>
        /// reporting <c>IsOwner()</c>, so the disputed branch can never admit a creature to the
        /// simulated set.
        /// </summary>
        public static bool IsAuthoritative(BaseAI ai)
        {
            if (ai == null) return false;

            ZNetView nview = ai.m_nview;
            if (nview == null) nview = ai.GetComponent<ZNetView>();

            if (nview == null) return ZNet.instance != null && ZNet.instance.IsServer();

            return nview.IsOwner();
        }

        /// <summary>The <see cref="Character"/> spelling of <see cref="IsAuthoritative(BaseAI)"/>,
        /// resolving through the publicized <c>Character.m_nview</c> rather than a component
        /// lookup.</summary>
        public static bool IsAuthoritative(Character c)
        {
            if (c == null) return false;

            ZNetView nview = c.m_nview;
            if (nview == null) nview = c.GetComponent<ZNetView>();

            if (nview == null) return ZNet.instance != null && ZNet.instance.IsServer();

            return nview.IsOwner();
        }

        // The rule the registry itself uses. No fallback rung: a creature whose networking view is
        // missing or invalid is not one this peer may claim to simulate, and answering "yes"
        // because we could not tell would put two peers' brains on one body.
        private static bool IsOwnedByThisPeer(ZNetView nview) =>
            nview != null && nview.IsValid() && nview.IsOwner();

        // =============================================================================
        // THE SWEEP
        // =============================================================================

        /// <summary>
        /// One amortised slice of the registry's maintenance. Call once per frame from the
        /// scheduler's <c>Update</c>, with the frame's <c>Time.time</c>.
        ///
        /// Validation runs before discovery so that a creature dropped this tick returns its track
        /// table to the pool before a newly discovered one rents a table - which keeps the pool's
        /// high-water mark at the size of the live set rather than the size of the live set plus
        /// one tick's churn.
        ///
        /// WHY THIS IS TRY/CATCHED BY HAND RATHER THAN THROUGH <see cref="Runtime.Guard"/>.
        /// <c>Guard</c> takes an <c>Action</c>, and the body needs <paramref name="now"/>, so
        /// every call would capture a closure - a heap allocation per frame, forever, in the one
        /// file whose stated budget is zero steady-state allocation. The behaviour is the same:
        /// swallow, report once, keep going.
        ///
        /// This method never reads <see cref="Runtime.Active"/>. Whether the registry is
        /// maintained at all is the scheduler's decision, made in the one place that owns that
        /// flag - the acceptance criterion "SoM inert means byte-for-byte vanilla" is only
        /// testable if exactly one component decides when SoM is running.
        /// </summary>
        public static void Tick(float now)
        {
            float dt = _lastTickTime < 0f ? 0f : Mathf.Clamp(now - _lastTickTime, 0f, MaxTickDelta);
            _lastTickTime = now;

            ResolveRosterRung();

            try
            {
                RunValidation(now, dt);
            }
            catch (Exception ex)
            {
                ReportSweepFailure("validation", 0, ex);
            }

            try
            {
                RunDiscovery(now, dt);
            }
            catch (Exception ex)
            {
                ReportSweepFailure("discovery", 0, ex);
            }
        }

        // ---------------------------------------------------------------------------
        // DISCOVERY - adds only
        // ---------------------------------------------------------------------------
        private static void RunDiscovery(float now, float dt)
        {
            List<BaseAI> roster = Roster();
            if (roster == null) return;

            int budget = Budget(roster.Count, dt, DiscoverySweepPeriod);

            for (int visited = 0; visited < budget; visited++)
            {
                int n = roster.Count;
                if (n == 0) break;

                // The list is vanilla's and is mutated by OnEnable/OnDisable between our ticks, so
                // the cursor is re-anchored on every visit rather than trusted from last frame. A
                // creature skipped or revisited because the list shifted underneath us costs
                // nothing: discovery is idempotent, and a skipped creature is seen next lap.
                if (_discoveryCursor >= n) _discoveryCursor = 0;

                BaseAI ai = roster[_discoveryCursor];

                // Advance BEFORE any early-out. Every early-out below is a `continue`, and a
                // cursor advanced at the bottom of such a loop is the same bug class as a
                // coroutine that can `continue` past its only yield (cross-cutting rule 7) - here
                // it would wedge the sweep on the first ineligible creature, forever.
                _discoveryCursor++;

                if (ai == null) continue;
                if (_byAi.ContainsKey(ai)) continue;

                TryRegister(ai, now);
            }
        }

        // ---------------------------------------------------------------------------
        // VALIDATION - drops, re-homes, and prunes
        // ---------------------------------------------------------------------------
        private static void RunValidation(float now, float dt)
        {
            int budget = Budget(_ordered.Count, dt, ValidationSweepPeriod);

            for (int visited = 0; visited < budget; visited++)
            {
                int n = _ordered.Count;
                if (n == 0) break;
                if (_validationCursor >= n) _validationCursor = 0;

                CreatureState st = _ordered[_validationCursor];

                bool keep;
                try
                {
                    keep = Validate(st, now);
                }
                catch (Exception ex)
                {
                    // A record we cannot even validate is a record we must not drive. Dropping is
                    // both the safe answer and self-healing: without it a single creature that
                    // throws on every visit would wedge the cursor and stall the whole sweep.
                    // The id is passed as an int, not concatenated into a message here. Building
                    // the string at the call site would allocate on every visit of a creature that
                    // throws every visit, no matter how well the logger throttles - the same
                    // argument-side mistake that made ~65% of v1's GC pressure debug strings
                    // nobody ever printed (brain survey §4.1).
                    ReportSweepFailure("validation", st.InstanceId, ex);
                    keep = false;
                }

                if (keep)
                {
                    // Reclaim slots for players this creature has not been evaluated against in a
                    // long time. Done here rather than in the scheduler because this sweep already
                    // visits every record on a bounded period, so the cost is already amortised
                    // and the scheduler does not need to carry a second timer per creature.
                    if (st.Tracks != null) st.Tracks.PruneStale(now, TrackPruneAge);
                    _validationCursor++;
                }
                else
                {
                    // Deliberately does NOT advance the cursor: RemoveAt shifts the tail down, so
                    // the successor has just slid into this index and must be visited. The
                    // `visited` counter still bounds the work, so a burst of drops cannot run long.
                    RemoveAt(_validationCursor);
                }
            }
        }

        /// <summary>
        /// Every way a registered creature stops qualifying, in the order they are cheapest to
        /// test. Returns false to drop the record.
        /// </summary>
        private static bool Validate(CreatureState st, float now)
        {
            if (st.Retired) return false;

            // 1. ZONE UNLOAD / DESTRUCTION. The Unity == operator is the whole test: the managed
            //    wrappers are still reachable from this record and are not null references, so
            //    nothing but the overloaded comparison can tell they are corpses. This also covers
            //    creature death for every creature that matters, because a killed creature is
            //    destroyed through ZNetScene rather than left standing.
            if (!st.Alive) return false;

            // 2. EXPLICIT DEATH. Kept for exactness even though vanilla's Character.IsDead() is
            //    `public virtual bool IsDead() { return false; }` (decompile L9365) and only
            //    Player overrides it - so for a real creature this is a constant false today.
            //    It is here because it is what vanilla's own FindEnemy tests, so a future build (or
            //    a modded Character subclass) that starts answering true gets the right treatment
            //    from SoM without anybody having to remember this file exists.
            if (st.Creature.IsDead()) return false;

            // 3. TAMED. Pets keep pure vanilla sensing, which is v1's rule and is what makes SoM's
            //    absence from the tamed path a feature rather than an omission. Tame state changes
            //    at runtime (DvergrAllies flips it from a SetTamed postfix), so it is re-tested
            //    here rather than assumed at registration. Guarded on Character.m_nview because
            //    vanilla's IsTamed dereferences it unconditionally (decompile L10621).
            if (st.Creature.m_nview != null && st.Creature.IsTamed()) return false;

            // 4. OWNERSHIP. An invalid ZNetView is folded in here rather than treated separately:
            //    it is definitionally not owned, and it is transient in exactly the same way an
            //    ownership handover is, so it deserves the same grace rather than an instant drop.
            bool owned = IsOwnedByThisPeer(st.View);
            st.IsOwner = owned;

            if (owned)
            {
                st.LastOwnedTime = now;
            }
            else if (now - st.LastOwnedTime > OwnershipGraceSeconds)
            {
                return false;
            }

            // Cheap, self-gating, and free when the interval has not elapsed. Doing it here means
            // exemption converges even for a creature the scheduler is currently tiering out.
            st.RefreshExemption(now);

            return true;
        }

        // =============================================================================
        // REGISTRATION
        // =============================================================================

        /// <summary>
        /// Registers a creature immediately, if it qualifies. Returns the record - the existing one
        /// if it was already registered - or null if the creature does not qualify.
        ///
        /// This is the LATENCY OPTIMISATION entry point, intended for a <c>BaseAI.OnEnable</c>
        /// postfix (see the type remarks - <c>OnEnable</c>, not <c>Awake</c>, is what governs
        /// <c>BaseAI.BaseAIInstances</c> membership). It is idempotent and it applies exactly the
        /// same eligibility test as the sweep, so calling it can only ever move a registration
        /// earlier - never make one happen that the sweep would have refused.
        /// </summary>
        public static CreatureState Register(BaseAI ai)
        {
            if (ai == null) return null;
            if (_byAi.TryGetValue(ai, out CreatureState existing)) return existing;

            return TryRegister(ai, Time.time);
        }

        /// <summary>
        /// Drops a creature immediately. Returns true if there was anything to drop.
        ///
        /// The matching latency optimisation, intended for a <c>BaseAI.OnDisable</c> prefix. Safe
        /// to call for a creature that was never registered, safe to call twice, and safe to call
        /// with a half-destroyed object - the record holds its own component references and does
        /// not need to dereference the argument beyond using it as a dictionary key.
        /// </summary>
        public static bool Unregister(BaseAI ai)
        {
            if (ReferenceEquals(ai, null)) return false;
            if (!_byAi.TryGetValue(ai, out CreatureState st)) return false;

            int index = _ordered.IndexOf(st);
            if (index >= 0)
            {
                RemoveAt(index);
                return true;
            }

            // Defensive: the dictionaries and the list disagreed. Reconcile rather than leave a
            // dangling key, and say so, because it means something wrote to one and not the other.
            _byAi.Remove(st.Ai);
            _byCharacter.Remove(st.Creature);
            st.Retire();
            _structuralVersion++;
            DroppedTotal++;
            ShadowsOfMidgard.Log?.LogWarning(
                $"[SoM/Registry] {st} was in the lookup tables but not in the iteration list. Reconciled.");
            return true;
        }

        /// <summary>
        /// Empties the registry and returns every track table to the pool. Call on world unload
        /// and on plugin teardown.
        ///
        /// Not optional and not merely tidy: the records hold strong managed references to
        /// <c>BaseAI</c>, <c>Character</c>, <c>ZNetView</c> and <c>Transform</c> wrappers, and a
        /// static dictionary survives a world change. Leaving them behind pins one destroyed
        /// wrapper set per creature of the previous world, for the lifetime of the process - the
        /// leak shape that brain survey §6.1 records in v1, where no <c>ClearAll</c> call site ever
        /// existed.
        /// </summary>
        public static void Clear()
        {
            for (int i = 0; i < _ordered.Count; i++) _ordered[i].Retire();

            _ordered.Clear();
            _byAi.Clear();
            _byCharacter.Clear();

            _discoveryCursor = 0;
            _validationCursor = 0;
            _lastTickTime = -1f;
            _structuralVersion++;
        }

        private static CreatureState TryRegister(BaseAI ai, float now)
        {
            CreatureState st = Build(ai, now);
            if (st == null) return null;

            _byAi[ai] = st;
            _byCharacter[st.Creature] = st;
            _ordered.Add(st);

            _structuralVersion++;
            RegisteredTotal++;
            return st;
        }

        /// <summary>
        /// The eligibility test and the component resolution, in one place so that the sweep and
        /// the optimisation entry point cannot drift apart.
        ///
        /// =====================================================================================
        /// ANIMALS ARE IN, AS OF 2.0.1. THIS IS THE CONDITION THAT USED TO KEEP THEM OUT.
        /// =====================================================================================
        /// The previous version of this comment said <c>AnimalAI</c> was out of scope for 2.0 and
        /// that "when the AnimalAI flag lands, this one condition is what changes". It landed, and
        /// the condition is gone - but the sentence after it, "with no special case anywhere else
        /// in the codebase", was not true and had to be made true first. See
        /// <see cref="CreatureState.SupportsTargeting"/>, <c>AlertDriver.VanillaHasTarget</c> and
        /// <c>P_Character_SetMoveDir</c> for the three places that were quietly assuming a
        /// <c>MonsterAI</c> without saying so.
        ///
        /// WHY ADMITTING THEM IS THE WHOLE FEATURE. The three sense prefixes patch
        /// <c>BaseAI.CanSeeTarget</c> / <c>CanHearTarget</c> / <c>CanSenseTarget</c>, which
        /// <c>AnimalAI</c> already routes through twice per tick - once in <c>FindEnemy</c> to
        /// acquire (decompile L5206) and once per tick to retain and alert (L3769). Both were
        /// firing for animals all along and both were answering "no opinion" for the single
        /// reason that no record existed. Admitting the creature is the switch.
        ///
        /// WHAT IS STILL REFUSED. Anything with no <c>Character</c>, a <c>Player</c>, a tamed
        /// creature, a dead one, or one this peer does not own - unchanged. A <c>BaseAI</c>
        /// subclass that is neither <c>MonsterAI</c> nor <c>AnimalAI</c> (another mod's) is now
        /// ADMITTED and driven by sensing alone: both typed fields are null,
        /// <c>SupportsTargeting</c> is false, and every act-layer path that needs a target slot
        /// skips itself. That is the conservative answer - it can only ever perceive less than
        /// vanilla, never more.
        /// </summary>
        private static CreatureState Build(BaseAI ai, float now)
        {
            if (ai == null) return null;

            // Only meaningful on the fallback roster rung, which is Awake/OnDestroy-scoped and so
            // includes AIs that are disabled but not yet destroyed. The primary rung is
            // OnEnable/OnDisable-scoped and cannot contain one, so the native property call is
            // skipped entirely in the normal case.
            if (_rosterIncludesDisabled && !ai.isActiveAndEnabled) return null;

            // Casts, not component lookups: both derive from BaseAI (decompile L5623 and L3715)
            // and BaseAIInstances holds the concrete component. Both may be null; nothing below
            // this line requires either.
            MonsterAI monster = ai as MonsterAI;
            AnimalAI animal = monster == null ? ai as AnimalAI : null;

            // The user's off switch for the whole animal half. Off, an animal is refused exactly
            // as it was before 2.0.1 - no record, so every patch answers "no opinion" and animals
            // get pure vanilla perception. Null-guarded because the registry can legitimately run
            // before the config has been bound in a test harness, and a missing entry means the
            // shipped default rather than a throw.
            if (monster == null &&
                SOMConfig.DriveAnimals != null && !SOMConfig.DriveAnimals.Value) return null;

            Character creature = ai.m_character;
            if (creature == null) creature = ai.GetComponent<Character>();
            if (creature == null) return null;

            // Players carry no BaseAI, so this is unreachable through the roster. It is here
            // because Build is also reached from the public Register entry point, and a Player
            // admitted to the creature registry would be a creature tracking itself.
            if (creature is Player) return null;

            // "Character.Awake has run." Everything below dereferences Character state that Awake
            // populates, and vanilla's own IsTamed dereferences m_nview unconditionally. A creature
            // that fails this is picked up on the next discovery lap, at most one sweep period
            // later, by which time Awake has certainly run.
            if (creature.m_nview == null) return null;

            if (creature.IsDead()) return null;
            if (creature.IsTamed()) return null;

            ZNetView view = ai.m_nview;
            if (view == null) view = ai.GetComponent<ZNetView>();
            if (!IsOwnedByThisPeer(view)) return null;

            return new CreatureState(ai, monster, animal, creature, view, now);
        }

        private static void RemoveAt(int index)
        {
            CreatureState st = _ordered[index];

            // Ordered removal, not swap-with-last: the scheduler walks this list with a cursor,
            // and a swap would move an already-visited entry into an unvisited slot and vice
            // versa. At the design ceiling this is 200 reference copies on an event that happens a
            // few times a second.
            _ordered.RemoveAt(index);

            // The keys are the record's own references, which Retire deliberately leaves intact.
            // A destroyed Unity object is still a perfectly good key under UnityRefComparer -
            // that is the entire reason that comparer exists.
            _byAi.Remove(st.Ai);
            _byCharacter.Remove(st.Creature);

            st.Retire();

            _structuralVersion++;
            DroppedTotal++;
        }

        // =============================================================================
        // ROSTER RUNGS
        // =============================================================================

        /// <summary>
        /// Picks which vanilla roster to sweep, once.
        ///
        /// Both rungs are direct, compiled calls - no reflection, per the build constraints and per
        /// what v1's one reflected binding cost (it named the wrong declaring type, threw into a
        /// swallowing catch, and left a whole feature inert for the 1.x line). The choice is driven
        /// by <see cref="VanillaBind"/>, which has already probed both members and is the one place
        /// allowed to use reflection, because probing for existence is the only thing reflection is
        /// actually good at.
        /// </summary>
        private static void ResolveRosterRung()
        {
            if (_rosterRung != 0) return;

            // Probe has not run: use the member this assembly was compiled against. It is correct
            // by construction on the build SoM was compiled for, and VanillaBind will have the last
            // word as soon as it runs.
            if (!VanillaBind.Probed)
            {
                _rosterRung = 1;
                return;
            }

            if (VanillaBind.Ok(VanillaBind.BaseAI_BaseAIInstances))
            {
                _rosterRung = 1;
                return;
            }

            if (VanillaBind.Ok(VanillaBind.BaseAI_GetAllInstances))
            {
                _rosterRung = 2;
                _rosterIncludesDisabled = true;
                ShadowsOfMidgard.Log?.LogWarning(
                    "[SoM/Registry] BaseAI.BaseAIInstances did not bind; sweeping BaseAI.GetAllInstances() " +
                    "instead. That list is Awake/OnDestroy-scoped and includes disabled AIs, so the sweep " +
                    "now pays one liveness check per visit.");
                return;
            }

            _rosterRung = 3;
            ShadowsOfMidgard.Log?.LogError(
                "[SoM/Registry] no usable BaseAI roster on this build; the registry will stay empty and " +
                "every SoM patch will answer 'no opinion'. Perception is vanilla.");
        }

        /// <summary>
        /// EACH RUNG LIVES IN ITS OWN NON-INLINED METHOD ON PURPOSE. The JIT resolves every member
        /// token in a method body when it compiles that body, so if the two rungs shared one method
        /// - or if either were inlined into <see cref="Tick"/> - a build on which
        /// <c>BaseAI.BaseAIInstances</c> no longer exists would throw
        /// <c>MissingMemberException</c> while compiling the method containing the fallback, and
        /// the fallback would never get a chance to run. Separating them is what makes the second
        /// rung reachable at all.
        /// </summary>
        private static List<BaseAI> Roster()
        {
            switch (_rosterRung)
            {
                case 1: return RosterPrimary();
                case 2: return RosterFallback();
                default: return null;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<BaseAI> RosterPrimary() => BaseAI.BaseAIInstances;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<BaseAI> RosterFallback() => BaseAI.GetAllInstances();

        // =============================================================================
        // HELPERS
        // =============================================================================

        // How many entries this tick is allowed to visit so that a full pass takes `period`
        // seconds regardless of frame rate or of how often the scheduler calls Tick. Derived from
        // real elapsed time rather than a frame count, because a frame-count budget silently
        // halves the sweep rate at 30 fps - the same frame-rate coupling that made v1's tiers mean
        // different things on different machines (brain survey §7).
        private static int Budget(int count, float dt, float period)
        {
            if (count <= 0) return 0;

            int budget = Mathf.CeilToInt(count * dt / period);
            if (budget < MinVisitsPerTick) budget = MinVisitsPerTick;
            if (budget > MaxVisitsPerTick) budget = MaxVisitsPerTick;
            if (budget > count) budget = count;
            return budget;
        }

        // One line, then silence for the rest of the session. This runs every frame; unthrottled,
        // a sweep that throws would produce thousands of identical lines a minute and bury the
        // stack trace that could be acted on. The first failure is the one worth reading -
        // everything after it is fallout from the same cause.
        private static void ReportSweepFailure(string phase, int instanceId, Exception ex)
        {
            if (_reportedSweepFailure) return;
            _reportedSweepFailure = true;

            string who = instanceId == 0 ? "" : " (creature #" + instanceId + ")";
            ShadowsOfMidgard.Log?.LogError(
                $"[SoM/Registry] the {phase} sweep threw{who} (further occurrences suppressed). " +
                $"Creature membership may be stale until this is fixed: {ex}");
        }

        /// <summary>One line describing the registry's state. Allocates - diagnostics only.</summary>
        public static string DebugSummary()
        {
            int owned = 0, exempt = 0, drivable = 0, tracks = 0;
            for (int i = 0; i < _ordered.Count; i++)
            {
                CreatureState st = _ordered[i];
                if (st.IsOwner) owned++;
                if (st.IsExempt) exempt++;
                if (st.Drivable) drivable++;
                if (st.Tracks != null) tracks += st.Tracks.Count;
            }

            return $"[SoM/Registry] {_ordered.Count} registered ({owned} owned, {exempt} exempt, " +
                   $"{drivable} drivable), {tracks} live tracks, rung={_rosterRung}, " +
                   $"registered={RegisteredTotal} dropped={DroppedTotal} rev={_structuralVersion}";
        }
    }
}
