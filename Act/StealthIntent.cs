using UnityEngine;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // THE DURABLE HALF OF A DECISION
    // =====================================================================================
    //
    // WHY THIS TYPE EXISTS AT ALL. Two files state contracts that cannot both be honoured by
    // handing a StealthDecision straight from the scheduler to the act layer:
    //
    //   * Scheduler.ActHandler: "decision IS THE SCHEDULER'S SHARED INSTANCE. It is reset and
    //     rewritten for the very next pair, so a handler must consume it synchronously and must
    //     never retain the reference."
    //   * BehaviorSystem's header: "Apply() MUST be invoked from a MonsterAI.UpdateAI postfix,
    //     NEVER from an arbitrary MonoBehaviour.Update", because Character.m_moveDir is written by
    //     vanilla during its own UpdateAI and MoveTo advances the pathfinder by dt.
    //
    // The scheduler runs in the plugin's Update. Vanilla's AI tick runs in MonsterAI.UpdateAI, on
    // its own cadence, in a different phase of a different frame. So the decision has to survive
    // the gap - and it cannot survive it as a reference, because the scheduler reuses the object.
    //
    // This struct is that gap, and it is deliberately a VALUE type stored inline on CreatureState:
    // a per-creature StealthDecision would be one heap object per creature (~200 of them in the
    // acceptance scenario) carrying a StealthDebugData full of strings, kept alive for the whole
    // session, to transport six fields. The scheduler's stated allocation budget is zero.
    //
    // -------------------------------------------------------------------------------------
    // WHAT IS AND IS NOT CAPTURED
    // -------------------------------------------------------------------------------------
    // Exactly what BehaviorSystem.Apply and ExecuteAction read, and nothing else:
    //
    //   Action          -> the branch table's selector
    //   Movement        -> the Flee/StrategicRetreat branch's SetMoveDir
    //   SearchTarget    -> the Search/Investigate branch's MoveTo destination
    //   Group           -> the ally-call enqueue
    //   State/Detection -> the debugger line only
    //   PlayerId        -> which player the decision is ABOUT; every target branch is scoped to it
    //
    // NOT captured: SensingConfidence, Combat, Flee, DecisionReason, Debug. The first is a frozen
    // contract field that AwarenessSystem projects straight off the Track; the combat directive is
    // consumed by the attack patch from the Track's own rung; the rest are diagnostics that would
    // be stale by the time this is replayed anyway. Adding a field here means adding it to the
    // capture in PatchInstaller and the rehydration in P_MonsterAI_UpdateAI - all three or none.
    //
    // -------------------------------------------------------------------------------------
    // WHY IT CARRIES A TICK STAMP AND NOT ONLY A TIME
    // -------------------------------------------------------------------------------------
    // Two different questions are asked of the timestamps and they want different clocks:
    //
    //   "Is this intent from the CURRENT evaluation pass?" - asked by the capture, to decide
    //   whether an arriving decision is competing with a sibling track from this same pass or
    //   superseding a pass that has already finished. Frame identity is exact and integral;
    //   comparing Time.time floats for equality to answer it is the kind of thing that works until
    //   the day it does not.
    //
    //   "Is this intent still fresh enough to act on?" - asked by the UpdateAI postfix, and that is
    //   a duration in seconds, because the gap between capture and replay is measured in AI ticks,
    //   not frames.
    //
    // Both are stored. Neither is derivable from the other.
    // =====================================================================================

    /// <summary>
    /// The subset of a <see cref="StealthDecision"/> that survives from the scheduler's evaluation
    /// pass to vanilla's next AI tick for the same creature, stored inline on
    /// <see cref="CreatureState"/>.
    ///
    /// <see cref="Valid"/> is false on a default-constructed instance, so a creature that has never
    /// been evaluated carries no intent rather than an intent that happens to read as Idle.
    /// </summary>
    public struct StealthIntent
    {
        /// <summary>False until something has been captured. A zeroed struct is "no intent",
        /// never "Idle" - the two are different answers and only one of them is an instruction.</summary>
        public bool Valid;

        /// <summary>The player this intent is about, as a <c>long</c> player id, never a ZDOID
        /// (cross-cutting rule 4). Every target branch in the act layer is scoped to this player,
        /// so a creature can never drop or steal a target SoM did not reason about.</summary>
        public long PlayerId;

        /// <summary>The action the brain settled on.</summary>
        public AIBehaviorAction Action;

        /// <summary>The alertness rung, for the debug line only.</summary>
        public VanillaAlertness State;

        /// <summary>Detection for that pair, for the debug line only.</summary>
        public float Detection;

        /// <summary>The movement directive. Its no-opinion triple (zero direction, zero speed,
        /// <see cref="MovementStrategy.None"/>) is the common case and means VANILLA OWNS MOVEMENT -
        /// see the central restraint at the top of <see cref="BehaviorSystem"/>.</summary>
        public MovementDirective Movement;

        /// <summary>Where to search, when the creature has lost the player but still remembers
        /// where they were. Nullable on purpose: world origin is a legitimate coordinate and must
        /// not be confused with "never seen".</summary>
        public Vector3? SearchTarget;

        /// <summary>The group packet, carrying the call-for-help intent and its radius.</summary>
        public GroupBehavior Group;

        /// <summary><c>Time.time</c> at capture. Read by the replay's staleness gate.</summary>
        public float CapturedAt;

        /// <summary>
        /// <c>Scheduler.TicksRun</c> at capture - i.e. which evaluation pass produced this.
        /// Compared for EQUALITY by the capture to tell "a sibling track in the pass I am already
        /// holding an intent from" apart from "a new pass". Do not replace with a float compare.
        /// </summary>
        public long CapturedTick;

        /// <summary>Seconds after which a captured intent is no longer acted on.
        ///
        /// Sized off the scheduler's slowest real cadence rather than picked: the dormant tier
        /// evaluates every <see cref="Budget.DormantCadence"/> and a creature with no tracks visits
        /// on <see cref="Budget.IdleCadence"/>, so a horizon below the latter would throw away
        /// every intent a distant creature ever produces. It is deliberately the same order as
        /// <see cref="Budget.AnswerExpirySeconds"/>, which governs the same question for sensing
        /// answers: how long may SoM keep acting on a measurement it has not refreshed.
        ///
        /// v1 had NO such horizon. Its UpdateAI postfix replayed whatever decision was last cached,
        /// which the survey measured at up to 60 frames old, onto a creature that may since have
        /// gone to sleep or lost the player entirely.</summary>
        public const float MaxAgeSeconds = 1.5f;

        /// <summary>True when this intent is recent enough to drive vanilla with.</summary>
        public bool IsFresh(float now) => Valid && (now - CapturedAt) <= MaxAgeSeconds;

        /// <summary>
        /// Overwrites this intent from a freshly produced decision.
        ///
        /// <paramref name="tick"/> is <c>Scheduler.TicksRun</c>. See <see cref="CapturedTick"/>.
        /// </summary>
        public void CaptureFrom(StealthDecision d, long playerId, float now, long tick)
        {
            Valid = true;
            PlayerId = playerId;
            Action = d.RecommendedAction;
            State = d.State;
            Detection = d.DetectionLevel;
            Movement = d.Movement;
            SearchTarget = d.SearchTarget;
            Group = d.GroupBehavior;
            CapturedAt = now;
            CapturedTick = tick;
        }

        /// <summary>
        /// Writes this intent back into a scratch <see cref="StealthDecision"/> so the act layer -
        /// which takes a decision, and whose branch table is the one ported verbatim from v1 - can
        /// consume it unchanged.
        ///
        /// The caller owns <paramref name="into"/> and must have <see cref="StealthDecision.Reset"/>
        /// it first; everything not listed on this struct is therefore at its documented default
        /// rather than left over from a previous creature.
        /// </summary>
        public void RehydrateInto(StealthDecision into)
        {
            if (into == null) return;

            into.RecommendedAction = Action;
            into.State = State;
            into.DetectionLevel = Detection;
            into.Movement = Movement;
            into.SearchTarget = SearchTarget;
            into.GroupBehavior = Group;

            // Kept consistent with the two fields above so a consumer that reads ShouldSearch
            // rather than the action enum gets the same answer. ExecuteAction switches on the
            // action, so this is belt and braces, not load-bearing.
            into.ShouldSearch = SearchTarget.HasValue &&
                                (Action == AIBehaviorAction.Search || Action == AIBehaviorAction.Investigate);
        }

        /// <summary>Drops the intent. Called when a creature stops being drivable, so a creature
        /// that goes exempt, dies or changes hands cannot be driven from a decision made while it
        /// was still SoM's to drive.</summary>
        public void Invalidate()
        {
            Valid = false;
            PlayerId = 0L;
            SearchTarget = null;
        }
    }
}
