using UnityEngine;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // THE BRAIN'S OUTPUT TYPES - FROZEN SHAPE, RECYCLED INSTANCE
    // =====================================================================================
    //
    // WHAT IS IN THIS FILE, AND WHAT DELIBERATELY IS NOT. `StealthDecision` - one evaluation's
    // complete answer - and `StealthDebugData`, the diagnostic block hanging off it. Both are
    // copied field for field from v1 `Systems/UnifiedStealthTypes.cs`.
    //
    // The five enums (VanillaAlertness, AIBehaviorAction, MovementStrategy, TargetPriority,
    // FleeReason) and the four directive structs (MovementDirective, CombatDirective,
    // GroupBehavior, FleeDirective) live in `Api/StealthTypes.cs`, and AwarenessData /
    // AwarenessSystem live in `Compat/LegacyAwareness.cs`. None of them is redeclared here - a
    // second declaration of any of them is CS0101, not a merge.
    //
    // THE SHAPE IS FROZEN. v1's `StealthBrain.Evaluate` was `public` and returned this type, so
    // every field below is reachable from the v1 public surface and is resolved by NAME by anything
    // that reflected it - and by DECLARATION INDEX by anything that walked `Type.GetFields()`
    // positionally. Names, types and order are load-bearing on both types. Additions go on the end
    // only; nothing is renamed, reordered, retyped, or promoted to a property.
    //
    // EVERY MEMBER IS A FIELD, AND THAT IS NOT AN OVERSIGHT EITHER. Beyond the reflection argument,
    // `decision.Debug.Visibility = vis` and `decision.Movement.Direction = dir` - which is how every
    // one of v1's five evaluators writes its result - DO NOT COMPILE against a property that returns
    // a struct by value. Promoting `Movement`, `Combat`, `Flee`, `GroupBehavior` or `Debug` to a
    // property breaks the whole brain package in one edit.
    //
    // -------------------------------------------------------------------------------------
    // THE OWNERSHIP CONTRACT. READ THIS BEFORE WRITING `new StealthDecision()`.
    // -------------------------------------------------------------------------------------
    //
    // ONE INSTANCE PER CREATURE, OWNED BY THE SCHEDULER, REUSED FOR THE LIFE OF THE CREATURE.
    // `StealthDecision` is a class (see the type remarks for why it cannot go back to being a
    // struct), and the evaluation path runs at up to 20 Hz per creature at the 200-creature design
    // ceiling. Allocating one of these per creature per evaluation is thousands of heap objects a
    // second in a mod whose stated budget is ZERO steady-state allocation on per-frame paths.
    // v1 did exactly that - `Evaluate` opened with `new StealthDecision()` on every call - and it is
    // part of the ~1.1 MB/s of managed garbage the survey measured.
    //
    // The rules that make reuse safe:
    //
    //   1. CALL Reset() AT THE TOP OF EVERY EVALUATION, BEFORE ANY EVALUATOR TOUCHES THE INSTANCE.
    //      Not once per creature per frame - ONCE PER (creature, player) PAIR. v2 evaluates a Track
    //      per player, so one creature's single decision instance is written and read several times
    //      in one pass, and player B must not inherit player A's answer.
    //
    //   2. THE INSTANCE NEVER LEAVES SoM (cross-cutting rule 10). It is shared mutable scratch that
    //      is overwritten on the next evaluation. A compat or interop call that has to answer with a
    //      decision allocates a fresh one and copies out of this; handing this reference to another
    //      mod is a use-after-return that reports the wrong creature's answer and cannot be traced.
    //
    //   3. DO NOT HOLD THE REFERENCE ACROSS EVALUATIONS. Copy the two or three fields you actually
    //      need. Anything that must survive an evaluation belongs on `Track` or `CreatureState`,
    //      which are the things that persist by design.
    //
    //   4. MAIN THREAD ONLY. No locking, and the evaluators read `Time.time` and Unity transforms.
    //
    // WHY Reset() MUST BE TOTAL, WITH THE ACTUAL FAILURE. v1 got away with clearing almost nothing
    // because every decision was born zeroed. Its evaluators only re-created the nested directive
    // they each owned (`decision.Flee = new FleeDirective()` and friends). The fields NO v1
    // evaluator rewrites unconditionally are the ones that bite the instant the object is recycled:
    //
    //      SearchTarget      written only in MovementEvaluator's two search branches
    //      SearchRadius      same
    //      FleeConfidence    written only when a flee actually triggers
    //      Debug.*           never cleared at all, and three of its fields (LastKnownPosition,
    //                        SearchTarget, OverallConfidence) were never written by v1 either
    //
    // A partial reset leaves last evaluation's `SearchTarget` sitting on this evaluation's decision,
    // so a creature that has given up walks to a stale coordinate, or worse, to the position it
    // last saw a DIFFERENT player. It shows up only under load, only in multiplayer, and it looks
    // like a pathing bug rather than a stale field. Reset() therefore writes EVERY field, in
    // declaration order, the same discipline `Track.Reset` and `AwarenessSystem.Project` follow.
    // =====================================================================================

    /// <summary>
    /// One evaluation's complete answer for one (creature, player) pair: what was sensed, what
    /// state that puts the pair in, and what the creature should do about it.
    ///
    /// PRISTINE MEANS "INDISTINGUISHABLE FROM <c>new StealthDecision()</c>". No field below carries
    /// an initializer, so a fresh instance is all-default, and <see cref="Reset"/> reproduces
    /// exactly that. Keep the two in step: adding an initializer without adding the matching line to
    /// <see cref="Reset"/> makes a recycled decision differ from a fresh one, which is the single
    /// hardest class of bug to see in this file.
    ///
    /// ALL-DEFAULT IS ALSO THE CORRECT FAILURE ANSWER (cross-cutting rule 8). Nothing sensed,
    /// Unaware, no detection, no attack, no pursuit, no flee, no search - the vanilla floor. A
    /// decision that was reset and never filled in, because the budget ran out or an evaluator threw
    /// and was caught, therefore grants no perception that vanilla would not have granted anyway.
    ///
    /// NOT SEALED, ON PURPOSE. v1's was not sealed, this type is reachable from the v1 public
    /// surface, and sealing it would break a consumer that derived from it.
    /// </summary>
    // COMPLETE AI DECISION OUTPUT
    // Converted to class so decision mutations inside StealthBrain helper methods
    // persist for the caller. Previously a struct caused copies to be modified
    // and left the original (returned) decision with default values.
    //
    // v2 NOTE - DO NOT "OPTIMISE" THIS BACK INTO A STRUCT. The comment above is a bug report, not a
    // style preference: as a struct, `EvaluateSensing(..., decision)` mutated a COPY, and the caller
    // returned a decision full of defaults. The whole brain quietly did nothing. The performance
    // argument that motivates the struct rewrite is answered by Reset() and instance reuse, which
    // gets the same zero-allocation result without re-opening a silent-failure hole. It would also
    // reintroduce a second copy hazard v1 never had to survive: v2 hands the decision to evaluators
    // that also take `ref Track`, and a by-value decision alongside a by-ref track is exactly the
    // asymmetry that makes "half my writes stuck" look like a threading problem.
    public class StealthDecision
    {
        // SENSING
        // Answered by the sensing pass. These three are what the CanSeeTarget / CanHearTarget /
        // CanSenseTarget prefixes ultimately report, via the Track they are stamped onto.

        /// <summary>Derived "see OR hear", matching vanilla's static <c>CanSenseTarget</c>.</summary>
        public bool CanSense;

        public bool CanSee;
        public bool CanHear;

        /// <summary>
        /// How much the sensing model trusts its own answer, 0..1. Must be carried through to
        /// <c>Track.SensingConfidence</c>: it is projected into the frozen
        /// <c>AwarenessData.LastConfidence</c> field, and v1 computed it here and then dropped it,
        /// which is the always-zero <c>Confidence</c> bug that shipped for the whole 1.x line.
        /// </summary>
        public float SensingConfidence;

        // STATE

        /// <summary>
        /// The ladder rung this evaluation lands on. Copy it onto the track with
        /// <c>Track.EnterState</c>, never by assigning <c>Track.State</c> - only EnterState zeroes
        /// the dwell timer and re-arms the once-per-entry flee roll.
        /// </summary>
        public VanillaAlertness State;

        public float DetectionLevel;
        public TargetPriority TargetPriority;

        // PRIMARY BEHAVIOR
        public AIBehaviorAction RecommendedAction;

        // MOVEMENT
        public MovementDirective Movement;

        /// <summary>
        /// Where to search, or null for "nowhere". Null and <c>Vector3.zero</c> are NOT the same
        /// answer here - world origin is a real, reachable place, and a creature sent there is the
        /// visible symptom of a never-sensed track being treated as a search target. Anything
        /// deriving this from <c>Track.LastKnownPosition</c> must gate on <c>Track.HasEverSeen</c>.
        /// </summary>
        public Vector3? SearchTarget;

        public float SearchRadius;
        public bool ShouldSearch;

        /// <summary>
        /// The give-up horizon has elapsed for this pair. Compare against
        /// <c>Directives.GiveUpTime(cfg.GiveUpTime)</c> so a per-creature profile can move it.
        /// </summary>
        public bool ShouldGiveUp;

        // COMBAT
        public CombatDirective Combat;
        public bool ShouldPursue;

        // FLEEING
        public FleeDirective Flee;

        /// <summary>
        /// Confidence in the flee decision, 0..1. NOT a fresh random draw per evaluation: the roll
        /// is made once per state entry and memoised on <c>Track.FleeRolled</c> /
        /// <c>Track.FleeRollPassed</c>, because re-rolling every evaluation makes the real
        /// per-second flee probability a function of the scheduler tier (plan WP-5).
        /// </summary>
        public float FleeConfidence;

        // GROUP COORDINATION
        public GroupBehavior GroupBehavior;

        // METADATA

        /// <summary>Overall confidence in the whole decision, 0..1.</summary>
        public float Confidence;

        /// <summary>
        /// Human-readable reason, for the debug HUD and the log.
        ///
        /// BUILD IT FROM LITERALS OR NOT AT ALL. Roughly 65% of v1's GC pressure was debug text that
        /// nobody printed, produced unconditionally inside the evaluation (brain survey §4.1). A
        /// switch over interned literals costs nothing; string interpolation on this path costs an
        /// allocation per creature per evaluation and must be gated on the debug flag.
        ///
        /// Null after <see cref="Reset"/>, exactly as a freshly constructed decision is - v1's
        /// early-out decisions carried null here too, so consumers already tolerate it.
        /// </summary>
        public string DecisionReason;

        /// <summary>
        /// <c>Time.frameCount</c> as of the last completed evaluation, stamped by the brain at the
        /// end of a full pass. v1 used it as a same-frame cache test.
        ///
        /// IT IS NOT A FRESHNESS TEST ON A RECYCLED INSTANCE. Reset() puts it back to 0, and 0 is a
        /// real frame number at session start, so "FrameCounter != Time.frameCount" cannot
        /// distinguish "not yet filled in" from "filled in on frame 0". Freshness belongs to the
        /// scheduler, which knows when it last evaluated the pair; this field stays for the frozen
        /// surface and for diagnostics.
        /// </summary>
        public int FrameCounter;

        // DEBUGGING

        /// <summary>
        /// The diagnostic block. A field rather than a property so evaluators can write straight
        /// into it (<c>decision.Debug.Visibility = vis</c>); see the file header.
        /// </summary>
        public StealthDebugData Debug;

        /// <summary>
        /// Returns this instance to the pristine, all-default state - byte for byte what
        /// <c>new StealthDecision()</c> produces - so the scheduler can keep ONE decision per
        /// creature and reuse it instead of allocating per evaluation.
        ///
        /// CALL IT BEFORE EVERY EVALUATION, INCLUDING BETWEEN TWO PLAYERS OF THE SAME CREATURE IN
        /// THE SAME PASS. See the file header for what a partial or skipped reset actually looks
        /// like in play.
        ///
        /// Every field is written, in declaration order, including the ones that "obviously" default
        /// to zero, and the order is kept identical to the declarations above so that a field added
        /// to the type is visibly missing from this method during review. Allocation-free: the only
        /// reference-typed field is a string, and it is set to null rather than to "".
        /// </summary>
        public void Reset()
        {
            // ---- SENSING -------------------------------------------------------------
            CanSense = false;
            CanSee = false;
            CanHear = false;
            SensingConfidence = 0f;

            // ---- STATE ---------------------------------------------------------------
            State = VanillaAlertness.Unaware;
            DetectionLevel = 0f;

            // `TargetPriority` is a field whose name is also its type's name. C# resolves the
            // static member access to the TYPE here (the "Color Color" rule), which is why this
            // compiles and why AwarenessData's identical field initializer compiles. Do NOT try to
            // disambiguate it as `ShadowsOfMidgard.TargetPriority.None`: the plugin class is also
            // named ShadowsOfMidgard, so that prefix resolves to the TYPE and fails to build.
            TargetPriority = TargetPriority.None;

            // ---- PRIMARY BEHAVIOR ----------------------------------------------------
            RecommendedAction = AIBehaviorAction.Idle;

            // ---- MOVEMENT ------------------------------------------------------------
            // Whole-struct default assignment for the four directives. They are frozen types in
            // Api/StealthTypes.cs and carry no Reset of their own, and assigning `default` is total
            // by construction - a field appended to a directive is cleared here automatically,
            // whereas an enumerated field walk would silently miss it. This is also literally what
            // v1's evaluators did at the top of each phase (`decision.Flee = new FleeDirective()`).
            Movement = default(MovementDirective);

            // Null, not Vector3.zero: see the field remarks. This is the field that most obviously
            // breaks a creature when a reset is partial.
            SearchTarget = null;

            SearchRadius = 0f;
            ShouldSearch = false;
            ShouldGiveUp = false;

            // ---- COMBAT --------------------------------------------------------------
            Combat = default(CombatDirective);
            ShouldPursue = false;

            // ---- FLEEING -------------------------------------------------------------
            Flee = default(FleeDirective);
            FleeConfidence = 0f;

            // ---- GROUP COORDINATION --------------------------------------------------
            GroupBehavior = default(GroupBehavior);

            // ---- METADATA ------------------------------------------------------------
            Confidence = 0f;

            // Null rather than "" so the reset state is identical to `new StealthDecision()`, and
            // because a stale reason string reported as this evaluation's answer is worse than no
            // string at all.
            DecisionReason = null;

            FrameCounter = 0;

            // ---- DEBUGGING -----------------------------------------------------------
            // Through the struct's own Reset rather than a second `= default` here, so there is one
            // definition of what a pristine debug block is. Qualified with `this.` because
            // `using UnityEngine;` also puts a type named Debug in scope - the unqualified form
            // still binds to the field, but the qualified one says so to the reader.
            this.Debug.Reset();
        }

        /// <summary>
        /// Alias for <see cref="Reset"/>. Both names exist because several packages write against
        /// this type and "reset" and "clear" are equally natural for it; having both means no call
        /// site has to guess, and there is only ever one implementation.
        /// </summary>
        public void Clear() => Reset();
    }

    /// <summary>
    /// The per-evaluation diagnostic block: the four raw stealth factors, the sensing outcome, and
    /// the intermediate values each evaluator was working from.
    ///
    /// A STRUCT, embedded in <see cref="StealthDecision"/>, exactly as v1 had it - so it costs no
    /// second allocation and is reset along with its owner. It is a large struct (26 fields, most of
    /// them <c>Nullable&lt;T&gt;</c>), so do not pass it around by value on a hot path; write
    /// through <c>decision.Debug.X</c> and read the same way.
    ///
    /// THE NULLABLE FIELDS ARE NULLABLE ON PURPOSE. Null means "this evaluator did not run, or had
    /// no opinion", which is a different fact from 0 or false, and a debug overlay that renders 0
    /// where nothing was computed sends whoever is reading it after the wrong subsystem. Three of
    /// them - <see cref="LastKnownPosition"/>, <see cref="SearchTarget"/> and
    /// <see cref="OverallConfidence"/> - were never written by any v1 evaluator. They stay because
    /// the field set is frozen; they are still cleared by <see cref="Reset"/>, because a field
    /// nobody writes is precisely a field that would keep a recycled instance's stale value forever.
    /// </summary>
    public struct StealthDebugData
    {
        public float Visibility;
        public float Noise;
        public float Hiding;
        public float Camo;

        public bool CanSee;
        public bool CanHear;
        public bool CanSense;

        public VanillaAlertness State;
        public float DetectionLevel;

        public Vector3? LastKnownPosition;
        public Vector3? SearchTarget;
        public Vector3? SuggestedDirection;
        public float? SuggestedSpeed;
        public MovementStrategy? Strategy;

        public float? AggressionLevel;
        public float? SelfHealthPercent;
        public float? PlayerHealthPercent;

        public FleeReason? FleeReason;
        public float? FleeThreshold;
        public bool? IsStrategicRetreat;

        public int? NearbyAlliesCount;
        public bool? ShouldCallForHelp;
        public float? AlertRadius;

        public float OverallConfidence;
        public string DecisionReason;

        /// <summary>
        /// One-line trace of the whole decision. v1 built this with string interpolation on every
        /// evaluation of every creature whether or not anything was listening; gate it on the debug
        /// flag (brain survey §4.1).
        /// </summary>
        public string FullDecisionTrace;

        /// <summary>
        /// Returns this block to the all-default state.
        ///
        /// Spelled as a whole-struct assignment rather than 26 field assignments deliberately: it
        /// is TOTAL BY CONSTRUCTION, so a field appended to this type is covered without anyone
        /// remembering to come back here - and this type has no field that wants a non-zero pristine
        /// value, unlike <c>Track</c>, whose <c>Reset</c> has to enumerate because
        /// <c>TimeSinceSeen</c> must start at <c>NeverSeen</c> rather than at 0.
        ///
        /// Assigning <c>this</c> is legal inside a struct instance method and mutates the storage in
        /// place, so calling it on <c>decision.Debug</c> clears the decision's own copy - which only
        /// works because <c>Debug</c> is a field. If it were ever made a property, this call would
        /// silently clear a temporary and leave the real block untouched.
        /// </summary>
        public void Reset()
        {
            this = default(StealthDebugData);
        }

        /// <summary>Alias for <see cref="Reset"/>, matching <c>StealthDecision.Clear</c>.</summary>
        public void Clear() => Reset();
    }
}
