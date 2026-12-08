using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // "HELP, OVER HERE" - PERFORMED, NOT DECIDED
    // =====================================================================================
    //
    // GroupEvaluator already decided WHETHER this creature calls for help, using the per-creature
    // absolute deadline on CreatureState.Group. That decision is NOT re-made here, not softened here
    // and not second-guessed here. This file receives an intent and performs it. Two clocks for one
    // behaviour - a debounce owned by the decider and another owned by the actor - is how a cooldown
    // quietly becomes two cooldowns that disagree; StealthBrain's remarks on AllyCallCooldown say so
    // by name.
    //
    // -------------------------------------------------------------------------------------
    // WHY IT IS A SEPARATE FILE AT ALL: v1's BRAIN CALLED IT FROM INSIDE AN EVALUATION
    // -------------------------------------------------------------------------------------
    // v1's StealthBrain.DetermineAction reached out mid-decision and called
    // BehaviorSystem.CallNearbyAllies (_legacy/Systems/StealthBrain.cs:259). That helper mutated
    // OTHER creatures' AwarenessData - their DetectionLevel, their CurrentState, their
    // LastKnownPosition - halfway through the caller's own evaluation, before the caller's result had
    // even been written. The brain was therefore non-reentrant: evaluating creature A wrote detection
    // onto creatures B and C, whose own evaluations later in the same pass then read values the pass
    // itself had produced, and the outcome depended on iteration order. v2 keeps one direction of
    // travel - sensing, decision, action - and this file is the far end of it.
    //
    // -------------------------------------------------------------------------------------
    // WHAT "PERFORMING IT" MEANS - AND WHAT IT EXPLICITLY DOES NOT MEAN
    // -------------------------------------------------------------------------------------
    // It means driving each recipient's REAL BaseAI.Alert(), through AlertDriver, and - where SoM
    // owns the recipient - handing it a vanilla target through vanilla's own MonsterAI.SetTarget.
    //
    // It does NOT mean writing awareness state. v1 wrote DetectionLevel, CurrentState,
    // LastKnownPosition and TimeSinceSeen straight onto each ally's record, which is SoM inventing a
    // perception the ally never had: nothing in vanilla replicates it, no other client agrees with
    // it, and it survives no ownership handover. Alert() replicates by design (it writes
    // ZDOVars.s_alert when owner and RPCs the owner when not - L5330-5336), which is the entire
    // reason WP-7 deletes the IsAlerted patch. Using the replicated mechanism is the point.
    //
    // VANILLA DOES EXACTLY THIS OPERATION ITSELF. BaseAI.AggravateAllInArea (L5588-5597):
    //
    //     foreach (BaseAI baseAIInstance in BaseAIInstances)
    //         if (baseAIInstance.IsAggravatable() &&
    //             !(Vector3.Distance(point, baseAIInstance.transform.position) > radius))
    //         { baseAIInstance.SetAggravated(true, reason); baseAIInstance.Alert(); }
    //
    // Roster walk, distance test, Alert() - on every LOADED AI regardless of ownership. That is the
    // precedent for both the shape below and for alerting creatures this peer does not own.
    //
    // -------------------------------------------------------------------------------------
    // THE COST PROBLEM, AND THE TWO ANSWERS THIS FILE GIVES - THE BRIEF ASKS WHICH WAS CHOSEN
    // -------------------------------------------------------------------------------------
    // v1 ran `Physics.OverlapSphere(position, 30f)` with NO layer mask, from inside the brain, per
    // evaluation - the ALLOCATING overload, over every collider in a 30 m sphere, and it then built a
    // List<string> of collider names with debug switched off. BOTH of the following are done instead,
    // not one:
    //
    //   1. THE PHYSICS QUERY IS DELETED OUTRIGHT. The radius query is not a physics question. What is
    //      wanted is "which AI creatures are near this one", and vanilla maintains that list already:
    //      BaseAI.BaseAIInstances, a static List<BaseAI> of every enabled AI. A sqrMagnitude test per
    //      entry answers the same question with no broadphase, no collider-to-Character resolution,
    //      no layer mask to get wrong and no allocation - and it finds AI creatures specifically
    //      rather than every rock and tree collider inside 30 m. This is vanilla's own method for
    //      this exact operation (above), not a SoM invention.
    //
    //   2. IT IS AMORTISED ANYWAY, TO ONE PERFORMED CALL PER TICK. Even an allocation-free O(N) scan
    //      is unbounded if every creature can trigger one in the same frame. Requests go into a fixed
    //      ring buffer and Tick drains exactly <see cref="MaxDrainsPerTick"/> of them, so the
    //      per-frame cost is a constant - one roster lap - however many creatures decided to shout.
    //      Structurally this is VegetationSampler's stepper: no loop over requests, no way for a
    //      combination of skips to starve the queue, and the ring position advances before any
    //      early-out (cross-cutting rule 7's "yield unconditionally at the bottom", moved to the top
    //      where a later edit cannot skip past it).
    //
    // The two rates match by construction: GroupEvaluator's cooldown is 3 s (4.5 s from Alerted), so
    // at the 200-creature design ceiling the ARRIVAL rate cannot exceed ~67 requests/s even if every
    // single creature is Engaged, against a drain of one per frame - 60/s at 60 fps. The ring is a
    // shock absorber for a burst, not a backlog; see <see cref="Capacity"/>.
    //
    // THREADING. Main thread only. ALLOCATION. None in steady state - the ring is preallocated, the
    // roster walk is an indexer, and the only references held are nulled the moment a request is
    // drained.
    // =====================================================================================

    /// <summary>
    /// Performs the call-for-help intent that <see cref="GroupEvaluator"/> emitted on
    /// <see cref="StealthDecision.GroupBehavior"/>: raises the real alert state of nearby allied
    /// creatures and, where possible, hands them the target.
    /// </summary>
    public static class AllyCall
    {
        // =============================================================================
        // TUNING
        // =============================================================================

        /// <summary>
        /// How many queued calls are performed per <see cref="Tick"/>.
        ///
        /// ONE. Each performed call is a full lap of the loaded-AI roster, so this constant IS the
        /// per-frame cost bound: at the 200-creature design ceiling that is 200 sqrMagnitude tests
        /// plus a handful of faction tests for whoever is actually in range - single-digit
        /// microseconds - no matter how many creatures asked. Raising it trades that bound for
        /// latency SoM does not need: a call that lands a frame or two late is a creature that
        /// shouted a thirtieth of a second later, in a fight whose own cooldown is three seconds.
        /// </summary>
        public const int MaxDrainsPerTick = 1;

        /// <summary>
        /// Ring buffer depth.
        ///
        /// WHY 32. The arrival rate is bounded by GroupEvaluator's per-creature cooldown - 3 s
        /// Engaged, 4.5 s Alerted - so 200 creatures all fighting cannot produce more than about 67
        /// requests a second, against a drain of one per frame. The queue therefore exists to absorb
        /// the BURST when a group engages together, not to hold a backlog, and 32 entries is about
        /// half a second of drain at 60 fps - comfortably longer than any burst the cooldown permits
        /// and comfortably shorter than <see cref="MaxRequestAge"/>, so a request that survives the
        /// queue is still describing a live fight. It is fixed rather than growable on purpose: a
        /// queue that grows to meet demand converts a scheduling problem into an allocation problem
        /// and then into a latency problem, and the correct answer to "more requests than SoM can
        /// perform" is to drop some, loudly.
        /// </summary>
        public const int Capacity = 32;

        /// <summary>
        /// Seconds after which a queued request is discarded unperformed.
        ///
        /// A call for help describes a fight AT A MOMENT. Worst-case queue latency is
        /// <see cref="Capacity"/> frames - about 0.53 s at 60 fps - so one second only bites when the
        /// scheduler itself has stopped ticking at frame rate, which is exactly when the queued
        /// snapshot has stopped describing anything. Recruiting a neighbourhood on behalf of a fight
        /// that finished is worse than not recruiting it: it is aggression SoM invented out of its
        /// own latency, and cross-cutting rule 8 puts that in the one direction never allowed.
        /// </summary>
        public const float MaxRequestAge = 1f;

        /// <summary>
        /// Hard ceiling on the radius any single call may cover, in metres.
        ///
        /// The radius arrives on the decision, and it must be the SAME number the evaluator counted
        /// over, or the creature that decided it was in a group calls to a different set of creatures
        /// than the one it counted - which is why GroupEvaluator.NEARBY_ALLY_RADIUS is public. This
        /// constant is the defensive clamp on top of that, not a second policy: it is exactly the
        /// evaluator's radius, so a well-formed intent is never modified, and a malformed one (a
        /// future directive, a mod writing into the decision) cannot turn one creature's shout into a
        /// server-wide aggro event.
        /// </summary>
        public const float MaxAlertRadius = GroupEvaluator.NEARBY_ALLY_RADIUS;

        /// <summary>
        /// Seconds one noise roll stands for (2.1.1). A bystander - a creature friendly to the caller
        /// but of another species - rolls <c>OtherSpeciesCallChance</c> ONCE per window, not once per
        /// shout.
        ///
        /// WHY NOT PER SHOUT. A fight shouts every 3 s. At 10% per shout a bystander has joined a
        /// thirty-second fight two times in three, which is not "a slight chance", it is a delay. One
        /// roll per minute keeps the configured number meaning what it says: about one bystander in
        /// ten comes during a minute of commotion, and a long fight draws a few more.
        ///
        /// The roll is a hash of (bystander, hunted player, window), not a stored result, so there
        /// is no per-creature memory to prune, every caller in a pack gets the SAME answer from the
        /// same bystander (five shouting Necks are not five rolls), and whichever peer performs the
        /// call computes the same answer. The window is counted on the network clock for that reason.
        /// </summary>
        public const float NoiseWindow = 60f;

        // =============================================================================
        // THE QUEUE
        // =============================================================================

        // A queued call. The BaseAI reference is the only Unity object this file retains, and it is
        // held for at most Capacity frames and nulled the instant the slot is drained (Pools takes
        // the same precaution with its collider buffers, for the same reason: a retained wrapper
        // whose GameObject is destroyed a second later stays alive for as long as the container
        // does). The TARGET is stored as a long player id, never as a Player, a Character or a
        // ZDOID - cross-cutting rule 4, and it is also what makes a request survive the target
        // dying and respawning between the enqueue and the drain.
        private struct Pending
        {
            public BaseAI Caller;
            public long TargetPlayerId;
            public float Radius;
            public float RequestTime;
        }

        private static readonly Pending[] _ring = new Pending[Capacity];
        private static int _head;    // index of the oldest queued request
        private static int _count;

        // =============================================================================
        // COUNTERS - diagnostics only
        // =============================================================================

        private static int _requested;
        private static int _performed;
        private static int _droppedFull;
        private static int _droppedStale;
        private static int _droppedDead;
        private static int _coalesced;
        private static int _alliesReached;
        private static int _exemptSkipped;
        private static int _tracksSeeded;
        private static int _bystandersReached;   // other species that won the noise roll and came
        private static int _bystandersDeaf;      // other species that lost it and were left alone

        private static float _lastOverflowWarning = float.NegativeInfinity;
        private const float OverflowWarnInterval = 60f;

        private static bool _rosterFailed;

        /// <summary>Calls waiting to be performed.</summary>
        public static int PendingCount => _count;

        /// <summary>Allied creatures whose alert state SoM has raised through a call this session.</summary>
        public static int AlliesReached => _alliesReached;
        public static int Requested => _requested;
        public static int Performed => _performed;
        public static int TracksSeeded => _tracksSeeded;

        /// <summary>Creatures of another species that came on the noise roll this session.</summary>
        public static int BystandersReached => _bystandersReached;

        /// <summary>Creatures of another species in range of a call that did not come.</summary>
        public static int BystandersDeaf => _bystandersDeaf;

        // =============================================================================
        // ENQUEUE
        // =============================================================================

        /// <summary>
        /// Queues one call for help. Returns true when it was accepted.
        ///
        /// Called by <see cref="BehaviorSystem.Apply"/> when
        /// <c>decision.GroupBehavior.CallForHelp</c> is set. THE DECISION IS NOT RE-EXAMINED HERE:
        /// GroupEvaluator applied the state gate (Engaged, or Alerted with at least one ally), the
        /// census-freshness gate and the cooldown, and StealthBrain.DetermineAction re-asserted the
        /// rung gate on the emitted intent. Everything below is a well-formedness check on the
        /// request itself, not a second opinion about whether it should happen.
        ///
        /// <paramref name="targetPlayerId"/> may be 0 for "no identified player": the call still
        /// happens, as an alert-only shout. That is the honest degradation - the caller genuinely is
        /// fighting something - and it is strictly less than a targeted call.
        /// </summary>
        public static bool Request(CreatureState caller, long targetPlayerId, float radius, float now)
        {
            // No alert capability means this file cannot do the only thing it does. Rule 8: vanilla
            // owns alertness entirely and there is no second rung, because the only conceivable one
            // is writing awareness state, which is precisely what v1 did and what this design
            // removes.
            if (!AlertDriver.Available) return false;
            if (!Runtime.Perceiving) return false;
            if (!Enabled) return false;   // the server's switch (2.1.1)

            if (caller == null || !caller.Drivable) return false;

            BaseAI ai = caller.Ai;
            if (ai == null) return false;

            // A non-positive or non-finite radius carries no geometry. Refuse rather than substitute
            // a default: a request whose radius did not survive the decision is a bug in the
            // producer, and quietly repairing it here would hide it.
            if (float.IsNaN(radius) || radius <= 0f) return false;
            if (radius > MaxAlertRadius) radius = MaxAlertRadius;

            // COALESCE PER CALLER. One creature can produce several decisions in one pass - one per
            // tracked player - and although GroupEvaluator's absolute deadline means only the first
            // of them raises CallForHelp, a second request from the same creature would be a second
            // roster lap for an identical outcome. The scan is over at most Capacity slots with a
            // reference compare each, which is cheaper than the lap it prevents. It is a performance
            // guard, not a correctness one: the deadline is what makes the behaviour idempotent.
            for (int i = 0; i < _count; i++)
            {
                int slot = (_head + i) % Capacity;
                if (ReferenceEquals(_ring[slot].Caller, ai))
                {
                    _coalesced++;
                    return false;
                }
            }

            if (_count >= Capacity)
            {
                // DROP THE NEWEST, NOT THE OLDEST. The queue is FIFO and the entries already in it
                // are about to be served; evicting one to make room for this would throw away work
                // that is a frame from completing in order to serve a request whose creature will be
                // free to ask again after its own cooldown. A dropped call is a call that does not
                // happen - never a wrong call.
                _droppedFull++;
                WarnOverflow(now);
                return false;
            }

            int tail = (_head + _count) % Capacity;
            _ring[tail].Caller = ai;
            _ring[tail].TargetPlayerId = targetPlayerId;
            _ring[tail].Radius = radius;
            _ring[tail].RequestTime = now;
            _count++;

            _requested++;
            return true;
        }

        // =============================================================================
        // THE STEPPER
        // =============================================================================

        /// <summary>
        /// Performs up to <see cref="MaxDrainsPerTick"/> queued calls. The scheduler calls this once
        /// per frame.
        ///
        /// STRUCTURALLY INCAPABLE OF STARVING ITSELF, and not by being careful: the slot is popped
        /// and its Unity reference nulled BEFORE any of the early-outs, so no combination of dead
        /// callers, expired requests or absent targets can leave the ring standing still, and no
        /// future edit that adds another early-out can reintroduce it. That is VegetationSampler's
        /// "advance unconditionally at the top" - cross-cutting rule 7's discipline expressed as
        /// structure rather than as vigilance.
        /// </summary>
        public static void Tick(float now)
        {
            if (_count == 0) return;

            // Not gated on Runtime.Perceiving at the top: the ring must keep draining while SoM is
            // inert so that re-enabling mid-session does not perform a queue of stale calls from
            // before the switch. Each drained request is individually refused below.
            for (int drained = 0; drained < MaxDrainsPerTick && _count > 0; drained++)
            {
                // POP FIRST, UNCONDITIONALLY.
                int slot = _head;
                Pending req = _ring[slot];

                _ring[slot].Caller = null;              // do not pin a wrapper past its slot's life
                _ring[slot].TargetPlayerId = 0L;
                _head = (_head + 1) % Capacity;
                _count--;

                try
                {
                    Perform(in req, now);
                }
                catch (Exception ex)
                {
                    // A request that throws is dropped, which is also self-healing: the ring has
                    // already advanced, so one poisonous entry cannot wedge the queue.
                    ReportOnce("AllyCall.Perform", ex);
                }
            }
        }

        private static void Perform(in Pending req, float now)
        {
            if (!AlertDriver.Available) return;
            if (!Runtime.Perceiving) return;

            // Switched off between the enqueue and now (a server push mid-fight): the queued call is
            // dropped, not performed late.
            if (!Enabled) return;

            BaseAI callerAi = req.Caller;

            // Unity's overloaded ==: the caller may have been destroyed between the enqueue and now,
            // which is a normal outcome for a creature that was losing a fight badly enough to shout.
            if (callerAi == null) { _droppedDead++; return; }

            // The fight has moved. See MaxRequestAge. A negative age means the clock restarted under
            // us (a world reload resets Time.time), so the stamp describes a previous session.
            float age = now - req.RequestTime;
            if (age < 0f || age > MaxRequestAge) { _droppedStale++; return; }

            // Re-resolve the record rather than carrying one across the frame boundary: a
            // CreatureState handed out by the registry is good for the rest of the CURRENT frame
            // only, and the caller may have been dropped, disowned or marked exempt in between.
            CreatureState caller;
            if (!CreatureRegistry.TryGet(callerAi, out caller) || caller == null || !caller.Drivable)
            {
                _droppedDead++;
                return;
            }

            Character callerChar = caller.Creature;
            if (callerChar == null || callerChar.IsDead()) { _droppedDead++; return; }

            // The player the call is about, if this peer has them instantiated. Null is a normal
            // answer with two distinct causes - no id was recorded, or the player is remote and not
            // loaded here - and both degrade the same way: the allies are alerted but handed no
            // target, so their own FindEnemy acquires normally through SoM's sense prefixes. That is
            // exactly the degradation VanillaBind documents for a missing target write.
            Player targetPlayer = null;
            Character targetChar = null;
            if (req.TargetPlayerId != 0L)
            {
                PlayerProfile profile;
                if (PlayerRegistry.TryGet(req.TargetPlayerId, out profile) && profile != null)
                {
                    Player player = profile.Player;
                    if (player != null && !player.IsDead())
                    {
                        targetPlayer = player;
                        targetChar = player;
                    }
                }
            }

            Vector3 origin = caller.Tf.position;
            float radiusSq = req.Radius * req.Radius;

            int reached = 0;
            int considered = 0;
            int bystandersBefore = _bystandersReached;

            // Read once per performed call, not once per roster entry.
            _noiseChance = NoiseChance01();
            _noiseBucket = NoiseBucket();

            List<BaseAI> roster = TryRoster();
            if (roster != null)
            {
                // roster.Count is re-read on every iteration rather than cached. The list is
                // VANILLA'S, maintained by BaseAI.OnEnable/OnDisable, and this loop calls back into
                // vanilla (Alert -> SetAlerted -> effect spawn, MessageHud) - so it can genuinely
                // change size underneath us. Re-reading turns a possible IndexOutOfRange into "one
                // creature was skipped this lap", which for an ally call is not a defect at all.
                for (int i = 0; i < roster.Count; i++)
                {
                    considered++;
                    if (Consider(roster[i], callerAi, origin, radiusSq, targetChar, req.TargetPlayerId, now)) reached++;
                }
            }
            else
            {
                // DEGRADED RUNG. Only creatures SoM itself has registered - i.e. owned,
                // non-exempt, non-tamed AI, which since 2.0.1 means AnimalAI as well as
                // MonsterAI. An animal recipient is filtered by vanilla's own IsEnemy faction
                // test like anything else and, having no target slot, receives the alert only
                // and never a target. Strictly fewer recipients than vanilla's roster, which is
                // the safe direction, and it is the only rung available if BaseAIInstances is gone.
                for (int i = 0; i < CreatureRegistry.Count; i++)
                {
                    CreatureState other = CreatureRegistry.At(i);
                    if (other == null) continue;
                    considered++;
                    if (Consider(other.Ai, callerAi, origin, radiusSq, targetChar, req.TargetPlayerId, now)) reached++;
                }
            }

            _performed++;
            _alliesReached += reached;

            // Counts only. v1 passed a pre-joined string.Join of ally names, which ran on every ally
            // call with debug switched off; the v2 debugger takes values and formats inside its own
            // gate. A null target renders as "<null>", which is the correct reading of an alert-only
            // call. `considered` is the number of roster entries EXAMINED, not the number in range -
            // it is the size of the lap, which is what a reader chasing the cost of this file wants.
            StealthDebugger.LogAllyCall(callerChar, targetPlayer, req.Radius, considered, reached,
                                        _bystandersReached - bystandersBefore);
        }

        // ---------------------------------------------------------------------------
        // THE SWITCH AND THE NOISE ROLL (2.1.1)
        // ---------------------------------------------------------------------------

        /// <summary>The server-synced switch <c>1 - Systems / EnableCallForHelp</c>.</summary>
        public static bool Enabled
        {
            get
            {
                StealthConfigModel cfg = SOMConfig.Active;
                return cfg == null || cfg.EnableCallForHelp;
            }
        }

        // Set by Perform for the lap it is about to walk. Main thread only, like everything here.
        private static float _noiseChance;
        private static long _noiseBucket;

        // The setting is a percent; a NaN (a hand-edited file) reads as 0, the direction that calls
        // fewer creatures.
        private static float NoiseChance01()
        {
            StealthConfigModel cfg = SOMConfig.Active;
            float percent = cfg != null ? cfg.OtherSpeciesCallChance : 0f;
            if (float.IsNaN(percent) || percent <= 0f) return 0f;
            return percent >= 100f ? 1f : percent * 0.01f;
        }

        // The network clock, so every peer counts the same window. Without a ZNet (never the case
        // while a call can be performed) the local clock is the only one there is.
        private static long NoiseBucket()
        {
            double t = ZNet.instance != null ? ZNet.instance.GetTimeSeconds() : Time.time;
            return (long)Math.Floor(t / NoiseWindow);
        }

        /// <summary>
        /// The noise roll for one bystander: a number in [0, 1) fixed by who the bystander is, which
        /// player the fight is about and which <see cref="NoiseWindow"/> it is. The bystander comes
        /// when this is below the configured chance. PURE, so tools\kin-check can measure its spread.
        /// </summary>
        public static float NoiseRoll(long zdoUser, uint zdoId, long targetPlayerId, long bucket)
        {
            ulong h = Mix((ulong)zdoUser);
            h = Mix(h ^ zdoId);
            h = Mix(h ^ (ulong)targetPlayerId);
            h = Mix(h ^ (ulong)bucket);
            return (h >> 40) * (1f / 16777216f);   // the top 24 bits: exact in a float
        }

        // splitmix64's finaliser: every input bit reaches every output bit, which a plain XOR of ids
        // that differ by one (creatures spawned together) would not give.
        private static ulong Mix(ulong z)
        {
            unchecked
            {
                z += 0x9E3779B97F4A7C15UL;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        // Whether a creature of another species comes on this call. A bystander whose ZDO cannot be
        // read has no identity to roll on and stays out - fewer recipients, never more.
        private static bool HearsTheNoise(BaseAI other, long targetPlayerId)
        {
            if (_noiseChance <= 0f) return false;
            if (_noiseChance >= 1f) return true;

            ZNetView nview = other.m_nview;
            ZDO zdo = nview != null && nview.IsValid() ? nview.GetZDO() : null;
            if (zdo == null) return false;

            ZDOID id = zdo.m_uid;
            return NoiseRoll(id.UserID, id.ID, targetPlayerId, _noiseBucket) < _noiseChance;
        }

        // ---------------------------------------------------------------------------
        // THE RECIPIENT FILTER
        // ---------------------------------------------------------------------------

        /// <summary>
        /// Decides whether one creature is an ally worth shouting to, and if so, shouts. Returns true
        /// when the recipient was actually acted on.
        ///
        /// The order is cheapest-and-most-decisive first, and the ZDO read (the exemption check) is
        /// last, so it is paid only for genuine candidates.
        /// </summary>
        private static bool Consider(BaseAI other, BaseAI callerAi, Vector3 origin, float radiusSq,
                                     Character targetChar, long targetPlayerId, float now)
        {
            if (other == null) return false;

            // Reference identity, not Unity ==: this is "is this the same component", and the caller
            // is provably alive, so the destroyed-equals-null fiction has nothing to contribute.
            if (ReferenceEquals(other, callerAi)) return false;

            Character otherChar = other.m_character;
            if (otherChar == null) return false;
            if (otherChar.IsDead()) return false;

            // SLEEPING CREATURES ARE NOT WOKEN BY SHOUTING. Vanilla's own FindEnemy skips sleeping
            // creatures as targets (L5206) and MonsterAI.UpdateAI returns early while asleep
            // (L5964); a sleeping creature is woken by proximity or by damage, not by a neighbour's
            // aggro. Recruiting one would be perception vanilla does not grant. v1 skipped them too.
            if (other.IsSleeping()) return false;

            // Squared distance - the comparison does not need the square root, and this runs once per
            // loaded AI per performed call. Vanilla's AggravateAllInArea uses Vector3.Distance here;
            // the answer is identical and this one is cheaper.
            Vector3 delta = other.transform.position - origin;
            if (delta.sqrMagnitude > radiusSq) return false;

            // THE ALLY TEST, USING VANILLA'S OWN FACTION MODEL. BaseAI.IsEnemy (L4993/L4998) already
            // encodes groups, factions, tamed-ness and aggravation - including the Dvergr special
            // cases that DvergrAllies depends on. An ally is simply a creature the caller is NOT an
            // enemy of. Re-deriving this from GetFaction() by hand would be a second, disagreeing
            // implementation of the one rule the whole game arbitrates hostility with. Note that
            // IsEnemy(a, a) is false, so this also refuses self even if the identity test above ever
            // stopped catching it.
            if (callerAi.IsEnemy(otherChar)) return false;

            // AND THE RECIPIENT MUST ACTUALLY HAVE A QUARREL WITH THE TARGET. Skipped when the player
            // is not loaded here, because the question cannot be asked - the caller's own hostility
            // is then the only evidence available, and same-faction creatures share it in practice.
            if (targetChar != null && !other.IsEnemy(targetChar)) return false;

            // ITS OWN KIND ANSWERS; ANYTHING ELSE ONLY IF IT HEARS THE COMMOTION (2.1.1). "Not an
            // enemy of the caller" is every creature of the caller's faction - for a Neck that is
            // every boar, bear, greydwarf and troll in the Meadows and the Black Forest, which is
            // what 2.1.0 called. The call is addressed to the caller's family (Kin). A creature of
            // another species is a bystander: it comes on the noise roll - the server's
            // OtherSpeciesCallChance, once per NoiseWindow - and is otherwise left exactly as it was.
            bool bystander = !Kin.SameFamily(callerAi.m_character, otherChar);
            if (bystander && !HearsTheNoise(other, targetPlayerId))
            {
                _bystandersDeaf++;
                return false;
            }

            // EXEMPT MEANS ENTIRELY ALONE. A creature another mod stamped SoMStealthExempt is not
            // alerted, is not handed a target, and is not counted. The live ZDO read is the right one
            // (a sibling may have stamped it a moment ago) and it is deliberately the last filter, so
            // it is paid only for creatures that were going to be shouted at. AlertDriver.RaiseAlert
            // repeats the test as belt and braces; the duplicate read is ~20 ns against a cached
            // ZNetView and it means neither layer can be the one that forgot.
            if (StealthExemption.IsExempt(other))
            {
                _exemptSkipped++;
                return false;
            }

            // THE ACTUAL EFFECT. Raise-only, through the real Alert(), which self-gates on
            // !IsAlerted() and routes itself to the owning peer by RPC when this peer does not own
            // the recipient. RaiseAlert answers false for an ally that was already alerted; that is
            // still a successful recruitment - it was already coming - so the return value below is
            // not conditioned on it.
            AlertDriver.RaiseAlert(other, now);

            // "Being told where the player is." Vanilla's own MonsterAI.SetTarget, which refuses to
            // steal an existing target and sets m_lastKnownTargetPos so the ally paths to the right
            // place. Owner-gated and capability-gated inside TryGiveTarget; for a recipient this peer
            // does not own it is a no-op and the alert alone is the effect, which is the documented
            // degradation and is exactly what vanilla's AggravateAllInArea achieves.
            MonsterAI otherMonster = other as MonsterAI;
            if (otherMonster != null && targetChar != null)
                BehaviorSystem.TryGiveTarget(otherMonster, targetChar);

            // THE ALLY'S OWN BRAIN MUST AGREE (2.1.0). Without this the call undid itself: on the ally's
            // next pass its track for this player still read Unaware, so the Idle action released the
            // target just handed over and DriveDown lowered the alert just raised - within about a
            // second, every time. Dormant until 2.1.0 because no call was ever made (no census).
            // Same synchronisation as the damage hook: being TOLD where the player is raises the rung
            // and the last known position, never CanSee/CanHear, so the ally walks to where the player
            // was, searches, and gives up on the normal timer unless it senses them itself.
            if (targetChar != null && targetPlayerId != 0L) SeedTrack(other, targetChar, targetPlayerId, now);

            if (bystander) _bystandersReached++;
            return true;
        }

        private static void SeedTrack(BaseAI other, Character targetChar, long targetPlayerId, float now)
        {
            if (!CreatureRegistry.TryGet(other, out CreatureState cs) || cs == null || !cs.Drivable || !cs.IsOwner) return;
            TrackTable tracks = cs.Tracks;
            if (tracks == null) return;
            ref Track trk = ref tracks.GetOrAdd(targetPlayerId, now);
            if (trk.PlayerId != targetPlayerId) return;
            StealthConfigModel cfg = SOMConfig.Active;
            float floor = cfg != null ? cfg.AlertedThreshold : 0.40f;
            if (trk.Detection < floor) trk.Detection = floor;
            if (trk.State < VanillaAlertness.Alerted) trk.EnterState(VanillaAlertness.Alerted);
            trk.LastKnownPosition = targetChar.transform.position;
            trk.TimeSinceSeen = 0f;
            trk.LastSeenTime = now;
            if (!trk.CanSee && !trk.CanHear) trk.Told = true;   // only if it is not already sensing them itself

            // Drop the ally's STALE intent. It was captured on the ally's last brain pass, before this call, and is
            // re-applied every UpdateAI tick for up to 1.5 s: an "Idle, Unaware" intent released the target handed
            // over above within a quarter second, and DriveDown then lowered the alert (autotest run 4 trace,
            // 2026-11-29). With no intent, nothing acts until the next brain pass reads the seeded track.
            cs.Intent.Invalidate();
            _tracksSeeded++;
        }

        // =============================================================================
        // ROSTER
        // =============================================================================

        // BaseAI.BaseAIInstances is added to in OnEnable and removed from in OnDisable, so it holds
        // exactly the enabled AIs - no liveness filter needed, unlike BaseAI.GetAllInstances().
        // Gated on the capability probe once it has run; before that, the member this assembly was
        // compiled against is correct by construction. Same ladder, same reasoning, as
        // CreatureRegistry.ResolveRosterRung.
        private static List<BaseAI> TryRoster()
        {
            if (_rosterFailed) return null;
            if (VanillaBind.Probed && !VanillaBind.Ok(VanillaBind.BaseAI_BaseAIInstances)) return null;

            try
            {
                return RosterPrimary();
            }
            catch (Exception ex)
            {
                _rosterFailed = true;
                ShadowsOfMidgard.Log?.LogWarning(
                    "[SoM/AllyCall] BaseAI.BaseAIInstances could not be read; ally calls now reach only the " +
                    "creatures SoM itself has registered - owned, non-exempt AI. That is strictly fewer " +
                    $"recipients, never more. {ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }

        // Isolated and non-inlined so that a build on which the member no longer exists throws while
        // JITting THIS tiny method - inside TryRoster's try - instead of poisoning the JIT of
        // TryRoster itself and taking the fallback down with it.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<BaseAI> RosterPrimary() => BaseAI.BaseAIInstances;

        // =============================================================================
        // CENSUS (2.1.0)
        // =============================================================================

        /// <summary>
        /// How many of its OWN KIND an ally call from <paramref name="caller"/> could reach right now: the
        /// same rules as <see cref="Consider"/> (alive, awake, within <see cref="MaxAlertRadius"/>, not an
        /// enemy of the caller, the caller's family, not exempt), minus the per-target test, and with no
        /// side effects.
        ///
        /// FAMILY ONLY (2.1.1). Bystanders of another species are not counted: a creature shouts to its
        /// pack, and a creature with no pack in range does not shout, so a lone Neck among boars stays a
        /// lone Neck however the noise chance is set. Bystanders can only overhear a call that the pack
        /// rule already allowed.
        ///
        /// WHY THIS EXISTS. Through 2.0.10 nothing ever counted. GroupEvaluator only calls for help when
        /// <c>CreatureState.Group</c> holds a current census, and <c>GroupMemory.SetCensus</c> had no caller
        /// anywhere, so the count was always "nobody counted", which reads as zero allies, and no creature
        /// ever called for help. The Scheduler now takes this census (see EvaluateTracks).
        ///
        /// The count is only a gate on whether to shout; who actually answers is still decided per ally,
        /// with the target test, in <see cref="Perform"/>. An over-count costs one shout that reaches
        /// nobody, never a wrong alert.
        /// </summary>
        public static int CountAllies(CreatureState caller)
        {
            if (caller == null || !caller.Drivable) return 0;
            if (!Enabled) return 0;
            BaseAI callerAi = caller.Ai;
            if (callerAi == null) return 0;

            Vector3 origin = caller.Tf.position;
            float radiusSq = MaxAlertRadius * MaxAlertRadius;
            int allies = 0;

            List<BaseAI> roster = TryRoster();
            if (roster != null)
            {
                for (int i = 0; i < roster.Count; i++)
                    if (IsAlly(roster[i], callerAi, origin, radiusSq)) allies++;
            }
            else
            {
                for (int i = 0; i < CreatureRegistry.Count; i++)
                {
                    CreatureState other = CreatureRegistry.At(i);
                    if (other != null && IsAlly(other.Ai, callerAi, origin, radiusSq)) allies++;
                }
            }
            return allies;
        }

        private static bool IsAlly(BaseAI other, BaseAI callerAi, Vector3 origin, float radiusSq)
        {
            if (other == null) return false;
            if (ReferenceEquals(other, callerAi)) return false;
            Character otherChar = other.m_character;
            if (otherChar == null || otherChar.IsDead()) return false;
            if (other.IsSleeping()) return false;
            if ((other.transform.position - origin).sqrMagnitude > radiusSq) return false;
            if (callerAi.IsEnemy(otherChar)) return false;
            if (!Kin.SameFamily(callerAi.m_character, otherChar)) return false;
            if (StealthExemption.IsExempt(other)) return false;
            return true;
        }

        // =============================================================================
        // TEARDOWN AND DIAGNOSTICS
        // =============================================================================

        /// <summary>
        /// Empties the queue and drops every retained reference. Call on world unload and plugin
        /// teardown, alongside <see cref="CreatureRegistry.Clear"/>.
        ///
        /// Not merely tidy: the ring holds strong managed references to <c>BaseAI</c> wrappers and it
        /// is a static array that survives a world change, so an unemptied ring pins up to
        /// <see cref="Capacity"/> destroyed wrappers from the previous world for the process
        /// lifetime. The queued calls are also meaningless in the new world - they name creatures and
        /// players that no longer exist, and Time.time has restarted, which is why
        /// <see cref="Perform"/> treats a negative age as stale.
        /// </summary>
        public static void Clear()
        {
            for (int i = 0; i < _ring.Length; i++)
            {
                _ring[i].Caller = null;
                _ring[i].TargetPlayerId = 0L;
                _ring[i].Radius = 0f;
                _ring[i].RequestTime = 0f;
            }

            _head = 0;
            _count = 0;

            _requested = 0;
            _performed = 0;
            _droppedFull = 0;
            _droppedStale = 0;
            _droppedDead = 0;
            _coalesced = 0;
            _alliesReached = 0;
            _exemptSkipped = 0;
            _tracksSeeded = 0;
            _bystandersReached = 0;
            _bystandersDeaf = 0;

            _lastOverflowWarning = float.NegativeInfinity;
            _rosterFailed = false;
        }

        /// <summary>One line describing the ally-call layer. Allocates - diagnostics only.</summary>
        public static string DebugSummary()
        {
            return $"[SoM/AllyCall] queued={_count}/{Capacity} requested={_requested} performed={_performed} " +
                   $"alliesReached={_alliesReached} otherSpecies[came={_bystandersReached} ignored={_bystandersDeaf}] " +
                   $"tracksSeeded={_tracksSeeded} exemptSkipped={_exemptSkipped} coalesced={_coalesced} " +
                   $"dropped[full={_droppedFull} stale={_droppedStale} dead={_droppedDead}] rosterFailed={_rosterFailed}";
        }

        // A full ring is a real, silent loss of behaviour, so it gets a line - but it is also a
        // condition that persists for as long as the fight does, so it gets a long re-warn interval
        // rather than one line per occurrence.
        private static void WarnOverflow(float now)
        {
            if (now - _lastOverflowWarning < OverflowWarnInterval) return;
            _lastOverflowWarning = now;

            ShadowsOfMidgard.Log?.LogWarning(
                $"[SoM/AllyCall] the {Capacity}-deep call queue is full; {_droppedFull} call(s) have been dropped " +
                "this session. Creatures that could not queue simply do not shout this time and will try again " +
                "after their own cooldown, so this can only reduce coordinated aggression, never inflate it. " +
                $"If it persists, calls are arriving faster than {MaxDrainsPerTick} per frame can be performed - " +
                "which means either the frame rate has collapsed or far more creatures are Engaged at once than " +
                $"the {GroupEvaluator.ALLY_CALL_COOLDOWN:F0}s cooldown was sized for. Re-reported at most every " +
                $"{OverflowWarnInterval:F0}s.");
        }

        // =============================================================================
        // ERROR REPORTING
        // =============================================================================

        // One line per site, then silence, for the same reason as everywhere else in the act layer:
        // a body that throws throws for every call, and an unthrottled log buries the stack trace
        // that could be acted on.
        private static readonly HashSet<string> _reported = new HashSet<string>();

        private static void ReportOnce(string site, Exception ex)
        {
            if (!_reported.Add(site)) return;

            ShadowsOfMidgard.Log?.LogError(
                $"[SoM] Exception in {site} (further occurrences suppressed) - the call for help was dropped and " +
                $"the allies were left exactly as vanilla had them: {ex}");
        }

        /// <summary>Clears the suppression set so a reload reports fresh failures. Teardown only.</summary>
        public static void ResetErrorSuppression() => _reported.Clear();
    }
}
