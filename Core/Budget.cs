using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// =====================================================================================
    /// THE EVALUATION BUDGET - how much work SoM may do this frame, and what it does when the
    /// answer is "no more".
    /// =====================================================================================
    ///
    /// Three separate mechanisms live here because they are three halves of one policy and
    /// splitting them across files is how they stop agreeing:
    ///
    ///   1. THE TIER TABLE. Distance to the nearest tracked player -> a tier -> a cadence. This is
    ///      v1's <c>StealthOvermind</c> tier table (25 m / 50 m / else, every 2 / 6 / 20 frames)
    ///      rebuilt in seconds rather than frames and in fractions of the creature's own sense
    ///      radius rather than in hardcoded metres. Frames were wrong because the cadence then
    ///      halved with the frame rate; hardcoded metres were wrong because a creature carrying
    ///      <c>SoM_SenseRangeMul = 4</c> sees four times as far as the tier table believed.
    ///
    ///   2. THE WALL-CLOCK FRAME BUDGET. A ceiling on the milliseconds one frame may spend
    ///      evaluating. v1's ceiling was five EVALUATIONS per frame, which does not adapt to how
    ///      expensive an evaluation is and which silently starved the model in exactly the
    ///      situation it mattered - brain survey §7 "where it blows up", item 2: at twenty
    ///      creatures inside 25 m the tier table demanded 600 evaluations a second and the ceiling
    ///      granted 300, so every creature ran at a third of its intended rate and nothing said so.
    ///
    ///   3. THE ANSWER HORIZON. What a consumer may still assert from a track the scheduler has
    ///      not refreshed. This is the half that is counter-intuitive; it has its own section
    ///      below and it is the reason this file exists rather than a handful of constants on the
    ///      scheduler.
    ///
    /// -------------------------------------------------------------------------------------
    /// WHY BUDGET EXHAUSTION MUST NOT FALL THROUGH TO VANILLA
    /// -------------------------------------------------------------------------------------
    /// Read this before "simplifying" the starved path into a <c>return true</c>.
    ///
    /// The instinct is that when SoM runs out of budget it should hold no opinion and let the
    /// original method run - that is what rule 9 says for every OTHER kind of uncertainty, and it
    /// reads as the humble, safe choice. It is neither. Verified facts §2.8:
    /// <c>MonsterAI.UpdateTarget</c> is called unconditionally from <c>UpdateAI</c>, which
    /// <c>MonoUpdaters.FixedUpdate</c> drives at a hard 20 Hz, and the <c>m_updateTargetTimer</c>
    /// block throttles <c>FindEnemy</c> ONLY - it closes before the
    /// <c>CanHearTarget</c>/<c>CanSeeTarget</c> pair on the current target. So every owned, awake,
    /// target-holding creature runs vanilla's sense methods twenty times a second, and vanilla's
    /// <c>CanSeeTarget</c> ends in an unconditional <c>Physics.Raycast</c> (API-CORRECTIONS, the
    /// verbatim body).
    ///
    /// Therefore "give up and let vanilla handle it" does not SAVE the cost of the raycast. It
    /// pays the same raycast, at 20 Hz, per creature, with no cap at all - which is strictly more
    /// than the capped work SoM was declining to do. A budget whose overflow path costs more than
    /// its normal path is not a budget.
    ///
    /// It is also not cheaper in PERCEPTION. Vanilla's answer is SoM's geometry minus every
    /// concealment term SoM subtracts (hiding, camouflage, the noise model, the detection ramp).
    /// Vanilla can therefore only ever say "sensed" at least as often as SoM would. Falling
    /// through under load is the failure mode where the mod stops working exactly when the player
    /// most needs it to.
    ///
    /// So: on a BUDGET failure SoM answers from its last measurement and lets that answer decay
    /// toward false. On a CAPABILITY failure - <see cref="Runtime.Degraded"/>, a binding that did
    /// not resolve, a patch that did not install - SoM falls through, because then it genuinely
    /// has no model and the floor is vanilla by definition (rule 8). The two failures are not the
    /// same failure and they do not get the same handling.
    ///
    /// -------------------------------------------------------------------------------------
    /// ALLOCATION
    /// -------------------------------------------------------------------------------------
    /// Static, allocation-free, no delegates. The only heap traffic is the throttled warning
    /// string, which is built at most once per <see cref="WarnThrottleSeconds"/>, and the debug
    /// summary, which is built only when the user has turned <c>LogPerformance</c> on.
    ///
    /// THREADING. Main thread only. <c>UnityEngine.Time</c> is not touched here - the scheduler
    /// threads its clock in - but the counters are not synchronised and nothing else should write
    /// them.
    /// </summary>
    public static class Budget
    {
        // =============================================================================
        // TIERS
        // =============================================================================

        /// <summary>Inside half the creature's own sense radius: the fight. Evaluated fastest and
        /// given a reserve slice of the frame budget so it degrades last.</summary>
        public const int TierNear = 0;

        /// <summary>Inside the creature's sense radius. Perception is possible right now.</summary>
        public const int TierActive = 1;

        /// <summary>Inside the warm margin - out of range, but close enough that a player walking
        /// in will find a creature whose tracks are already current rather than one starting from
        /// nothing.</summary>
        public const int TierBackground = 2;

        /// <summary>Beyond the warm margin, or no perceivable player at all. Nothing can be sensed;
        /// the only work left is letting existing tracks decay.</summary>
        public const int TierDormant = 3;

        /// <summary>Number of tiers, for anything that wants to size an array by them.</summary>
        public const int TierCount = 4;

        /// <summary>
        /// Seconds between full evaluations of a near-tier creature. Also the target period for one
        /// full cursor lap (<see cref="TargetLapPeriod"/>): a creature cannot be evaluated at its
        /// cadence if the cursor does not reach it that often, so the two are the same number by
        /// construction rather than by coincidence.
        ///
        /// 10 Hz against vanilla's 20 Hz sense cadence. Half rate is deliberate: SoM's answer is
        /// integrated (detection ramps over hundreds of milliseconds), so it is far less sensitive
        /// to sample rate than vanilla's instantaneous boolean, and the halving buys back the cost
        /// of the concealment model.
        /// </summary>
        public const float NearCadence = 0.1f;

        /// <summary>Seconds between evaluations of an active-tier creature.</summary>
        public const float ActiveCadence = 0.2f;

        /// <summary>Seconds between evaluations of a background-tier creature.</summary>
        public const float BackgroundCadence = 0.4f;

        /// <summary>
        /// Seconds between evaluations of a dormant creature THAT STILL HOLDS TRACKS.
        ///
        /// WHY IT IS NOT LONGER, WHICH IS THE TRAP. A dormant creature cannot sense anybody, so the
        /// obvious cadence is "hardly ever". But its existing tracks still have to DECAY, and
        /// <c>Perception</c> integrates decay, <c>TimeSinceSeen</c> and every give-up timer against
        /// the <c>dt</c> it is handed - which <see cref="StealthBrain.MaxEvalTimestep"/> clamps to
        /// half a second. Visiting every three seconds would therefore deliver half a second of
        /// decay per three seconds of real time, so a creature would take six times as long to
        /// forget you as the config says. Remembering longer is MORE perception (rule 8). Keeping
        /// every cadence at or below the clamp means the clamp never binds in steady state and only
        /// ever catches a genuine hitch, which is what it is for.
        /// </summary>
        public const float DormantCadence = 0.5f;

        /// <summary>
        /// Seconds between visits to a creature with NO tracks at all. There is nothing to decay
        /// and nobody to sense, so the only thing an evaluation could discover is that a player has
        /// come into range - and the cursor recomputes the tier on every lap regardless of this
        /// cadence, so that discovery is never actually delayed by it.
        /// </summary>
        public const float IdleCadence = 1.5f;

        /// <summary>Near tier boundary, as a fraction of the creature's own sense radius.</summary>
        public const float NearRadiusFraction = 0.5f;

        /// <summary>Active tier boundary. Exactly the sense radius: beyond it nothing can be
        /// perceived this instant.</summary>
        public const float ActiveRadiusFraction = 1f;

        /// <summary>
        /// Background tier boundary - the warm margin. v1 used a hardcoded 64 m cull against a 40 m
        /// visual range, i.e. 1.6x, "slightly wider than the tier so a creature walking into range
        /// is already warm" (StealthOvermind.cs:13). The reasoning was right; the constant was not,
        /// because it did not move when the range did.
        /// </summary>
        public const float BackgroundRadiusFraction = 1.5f;

        /// <summary>
        /// How far out a player may be and still be admitted to a creature's track table, as a
        /// fraction of the sense radius. Slightly outside the active tier so the track exists,
        /// with detection honestly at zero, before the player is close enough to be detected -
        /// otherwise the first evaluation inside range is also the track's first evaluation and
        /// its <c>dt</c> is zero, which delays detection by one visit.
        /// </summary>
        public const float TrackAdmitFraction = 1.15f;

        /// <summary>Floor on a sanitised sense radius. A directive multiplier can legally take a
        /// range to a tenth; it cannot be allowed to take the tier table to zero, where every
        /// creature would be dormant and nothing would ever decay.</summary>
        public const float MinSenseRadius = 5f;

        /// <summary>Ceiling on a sanitised sense radius. <c>SoM_SenseRangeMul</c> maxes at 10 and a
        /// profile can multiply on top of that, so an unbounded product is reachable from another
        /// mod's config file.</summary>
        public const float MaxSenseRadius = 512f;

        /// <summary>Seconds between evaluations for a creature in <paramref name="tier"/>. An
        /// out-of-range tier gets the slowest cadence, never the fastest - an unrecognised tier is
        /// a bug, and a bug must not be able to demand more CPU.</summary>
        public static float CadenceFor(int tier)
        {
            switch (tier)
            {
                case TierNear: return NearCadence;
                case TierActive: return ActiveCadence;
                case TierBackground: return BackgroundCadence;
                default: return DormantCadence;
            }
        }

        /// <summary>
        /// The tier for a creature whose nearest perceivable player is <paramref name="sqrDistance"/>
        /// away (SQUARED - the caller has it in that form from
        /// <see cref="PlayerRegistry.TryGetNearest"/> and the tier comparison does not need the
        /// square root; v1 paid for one per creature per frame at StealthOvermind.cs:64).
        ///
        /// A NaN or infinite distance - which is what "no perceivable player" resolves to - lands
        /// in <see cref="TierDormant"/>, because every comparison against NaN is false and the
        /// final <c>return</c> is the dormant one. That is deliberate rather than accidental, and
        /// it is the reason the comparisons are written as "is it inside" rather than "is it
        /// outside".
        /// </summary>
        public static int TierFor(float sqrDistance, float senseRadius)
        {
            float r = SanitiseRadius(senseRadius);

            float near = r * NearRadiusFraction;
            if (sqrDistance <= near * near) return TierNear;

            float active = r * ActiveRadiusFraction;
            if (sqrDistance <= active * active) return TierActive;

            float back = r * BackgroundRadiusFraction;
            if (sqrDistance <= back * back) return TierBackground;

            return TierDormant;
        }

        /// <summary>
        /// Clamps a computed sense radius into something the tier table can use. NaN is tested
        /// explicitly because <c>Mathf.Clamp</c> passes it straight through - a NaN radius would
        /// make every tier comparison false and park the whole registry in the dormant tier, which
        /// looks exactly like "the mod stopped working" and nothing would say why.
        /// </summary>
        public static float SanitiseRadius(float radius)
        {
            if (float.IsNaN(radius) || radius <= 0f) return MinSenseRadius;
            if (radius < MinSenseRadius) return MinSenseRadius;
            if (radius > MaxSenseRadius) return MaxSenseRadius;
            return radius;
        }

        // =============================================================================
        // THE WALL-CLOCK FRAME BUDGET
        // =============================================================================

        /// <summary>
        /// Fraction of the frame SoM may spend on creature evaluation. 10% of a 60 fps frame is
        /// 1.7 ms, which is what the acceptance case (200 creatures, 10 players) actually needs;
        /// see the arithmetic on <see cref="TargetLapPeriod"/>.
        /// </summary>
        public const float FrameShare = 0.10f;

        /// <summary>Floor on the per-frame allowance. Guarantees forward progress on a frame with a
        /// pathological delta, and stops a stuttering frame rate from feeding back into a smaller
        /// budget which makes the stutter worse.</summary>
        public const float MinFrameBudgetMs = 0.3f;

        /// <summary>Ceiling on the per-frame allowance. Without it a 200 ms loading-screen frame
        /// would authorise 20 ms of evaluation in one go - the spike the amortisation exists to
        /// prevent.</summary>
        public const float MaxFrameBudgetMs = 2f;

        /// <summary>
        /// The largest frame delta the budget maths will honour, in seconds. A longer real gap
        /// (alt-tab, level load, a GC pause) is clamped rather than repaid. Matches
        /// <see cref="StealthBrain.MaxEvalTimestep"/> and <c>CreatureRegistry</c>'s own clamp so
        /// all three agree about what "a hitch" is.
        /// </summary>
        public const float MaxHonouredFrameDelta = 0.5f;

        /// <summary>
        /// Target seconds for one full lap of the creature cursor. Equal to
        /// <see cref="NearCadence"/>: the cadence is a promise about how often a near creature is
        /// evaluated, and the cursor is the only thing that can keep it.
        ///
        /// THE ACCEPTANCE ARITHMETIC, WRITTEN OUT SO THE CONSTANTS CAN BE CHECKED RATHER THAN
        /// TRUSTED. 200 creatures, 10 players, 60 fps. The lap is 0.1 s = 6 frames, so ~34 visits
        /// per frame. A visit that is not due costs a nearest-player scan (10 squared distances)
        /// and a tier compare, call it 0.5 us => 17 us/frame. A visit that IS due costs one
        /// evaluation per track, and a track exists only for a player inside
        /// <see cref="TrackAdmitFraction"/> of the sense radius, so the pair count is nothing like
        /// 200x10 - in the pathological case where all ten players stand among all two hundred
        /// creatures it is 2000 pairs every 0.1 s at ~4 us each (the raycast dominates) = 80 ms/s
        /// = 1.3 ms/frame, which is inside a 1.7 ms budget with the near-tier reserve on top. In
        /// any realistic case it is a fraction of that. When it is not, the lap stretches and
        /// <see cref="NoteLapComplete"/> says so - which is the other half of the acceptance
        /// criterion.
        /// </summary>
        public const float TargetLapPeriod = NearCadence;

        /// <summary>The measured lap period is reported as a problem above this multiple of
        /// <see cref="TargetLapPeriod"/>. The acceptance criterion names 2x.</summary>
        public const float LapWarnMultiple = 2f;

        /// <summary>The lap period above which <see cref="NoteLapComplete"/> warns.</summary>
        public static float LapWarnPeriod => TargetLapPeriod * LapWarnMultiple;

        /// <summary>Minimum cursor visits per frame. Forward progress even at a zero delta, which
        /// is what the first frame after a load reports.</summary>
        public const int MinVisitsPerFrame = 1;

        /// <summary>
        /// Ceiling on cursor visits per frame. The cheap half of a visit is not free, and a
        /// registry of several thousand creatures (a raid on a base full of tames) would otherwise
        /// ask for a lap-sized burst in one frame. Hitting this ceiling stretches the lap, which is
        /// visible, rather than dropping frames, which is not attributable.
        /// </summary>
        public const int MaxVisitsPerFrame = 256;

        // Per-tier multipliers on the frame allowance. The near tier is allowed to overspend and
        // the far tiers are cut off early, so that when the budget binds it binds on the creatures
        // nobody can see first. This is the whole of SoM's load-shedding policy: there is no
        // priority queue, no sorting and no allocation - the cursor is round robin and the tier
        // decides how long into the frame that creature is still allowed to be expensive.
        private static readonly float[] _tierLimitMul = { 1.4f, 1f, 0.7f, 0.55f };

        private static readonly System.Diagnostics.Stopwatch _clock =
            System.Diagnostics.Stopwatch.StartNew();

        // Ticks -> milliseconds, resolved once. Stopwatch.Frequency is a constant of the machine.
        private static readonly double _msPerTick = 1000.0 / System.Diagnostics.Stopwatch.Frequency;

        private static long _frameStartTicks;
        private static float _frameLimitMs = MinFrameBudgetMs;

        /// <summary>Whether the frame delta handed to <see cref="BeginFrame"/> exceeded
        /// <see cref="MaxHonouredFrameDelta"/> - i.e. this frame is a hitch, not a frame. Exposed
        /// because a lap that contains one is excluded from the sweep measurement and a reader of
        /// that measurement deserves to know why it did not move.</summary>
        public static bool FrameHitched { get; private set; }

        /// <summary>Milliseconds of wall clock spent since <see cref="BeginFrame"/>.
        ///
        /// WALL CLOCK, NOT <c>Time.time</c>. The thing being bounded is how long the frame takes,
        /// which is a real-world quantity; <c>Time.time</c> is scaled and stops entirely when the
        /// game is paused, and a budget that never advances would authorise unbounded work on the
        /// pause frame.</summary>
        public static float ElapsedMs => (float)((_clock.ElapsedTicks - _frameStartTicks) * _msPerTick);

        /// <summary>The allowance computed for this frame, before the per-tier multipliers.</summary>
        public static float FrameLimitMs => _frameLimitMs;

        /// <summary>True when even the near tier has run out - i.e. nothing further may be
        /// evaluated this frame at all.</summary>
        public static bool Exhausted => !MayEvaluate(TierNear);

        /// <summary>
        /// Opens a frame. The scheduler calls this once, before anything else, with the frame
        /// delta it was handed.
        /// </summary>
        public static void BeginFrame(float frameDt)
        {
            _frameStartTicks = _clock.ElapsedTicks;

            float dt = frameDt;
            if (float.IsNaN(dt) || dt < 0f) dt = 0f;

            FrameHitched = dt > MaxHonouredFrameDelta;
            if (FrameHitched) dt = MaxHonouredFrameDelta;

            float ms = dt * 1000f * FrameShare;
            if (ms < MinFrameBudgetMs) ms = MinFrameBudgetMs;
            else if (ms > MaxFrameBudgetMs) ms = MaxFrameBudgetMs;

            _frameLimitMs = ms;

            // A lap that spans a hitched frame is not evidence of anything, so remember it and
            // suppress the warning for that lap rather than crying wolf every time the user
            // alt-tabs or the game loads a zone.
            if (FrameHitched) _lapHadHitch = true;

            FramesTotal++;
        }

        /// <summary>
        /// Milliseconds the frame spent on the non-discretionary work that runs before the creature
        /// cursor - registry maintenance, the roster and pose refresh, the vegetation sample and the
        /// per-player sensing pass.
        /// </summary>
        public static float PreludeMs { get; private set; }

        /// <summary>
        /// Closes the fixed part of the frame and reopens the clock for the creature cursor.
        ///
        /// WHY THE PRELUDE IS NOT CHARGED TO THE BUDGET. The budget exists to bound DISCRETIONARY
        /// work - work that can be deferred to the next lap without breaking anything. None of the
        /// prelude is discretionary: the registry has to be maintained or the cursor walks a stale
        /// list, and the four per-player factors have to be computed or every creature evaluation
        /// this frame reads the floor instead of a measurement (<c>PlayerProfile.SensesValid</c>).
        /// Charging it anyway would mean that a large enough roster consumed the whole allowance
        /// before the cursor ran at all, so the mod would quietly switch itself off on exactly the
        /// busy server it was rewritten for - and it would look like a budget working correctly.
        /// The prelude is measured and reported instead (<see cref="PreludeMs"/>), which is what
        /// makes it possible to notice it growing.
        /// </summary>
        public static void OpenEvaluationWindow()
        {
            PreludeMs = ElapsedMs;
            _frameStartTicks = _clock.ElapsedTicks;
        }

        /// <summary>
        /// Whether a creature in <paramref name="tier"/> may still be evaluated this frame.
        ///
        /// Asked once per creature, not once per track: the stopwatch read is a
        /// <c>QueryPerformanceCounter</c> transition, cheap but not free, and the granularity that
        /// matters is one creature's whole pass.
        /// </summary>
        public static bool MayEvaluate(int tier)
        {
            float mul = ((uint)tier < (uint)_tierLimitMul.Length) ? _tierLimitMul[tier] : _tierLimitMul[TierDormant];
            return ElapsedMs < _frameLimitMs * mul;
        }

        /// <summary>
        /// How many creatures the cursor should visit this frame to complete a lap in
        /// <see cref="TargetLapPeriod"/>. Mirrors <c>CreatureRegistry</c>'s own amortisation so the
        /// two sweeps behave the same way under the same hitch.
        /// </summary>
        public static int VisitQuota(int count, float frameDt)
        {
            if (count <= 0) return 0;

            float dt = frameDt;
            if (float.IsNaN(dt) || dt < 0f) dt = 0f;
            if (dt > MaxHonouredFrameDelta) dt = MaxHonouredFrameDelta;

            int quota = Mathf.CeilToInt(count * (dt / TargetLapPeriod));

            if (quota < MinVisitsPerFrame) quota = MinVisitsPerFrame;
            if (quota > MaxVisitsPerFrame) quota = MaxVisitsPerFrame;

            // Never more than one lap in a frame. Nothing new becomes due inside a single frame,
            // so a second lap would be pure waste, and it would also make the lap-period
            // measurement meaningless.
            if (quota > count) quota = count;

            return quota;
        }

        // =============================================================================
        // THE ANSWER HORIZON - the decay-toward-false policy
        // =============================================================================
        //
        // What a consumer (the sense patches, the HUD, the digest) may still assert from a track
        // the scheduler has not been able to refresh. See the type comment for why the answer is
        // NOT "hold no opinion and let vanilla run".
        //
        // The asymmetry is the whole design and it comes straight from rule 8:
        //
        //   - A NEGATIVE cached answer never expires. "SoM says this creature cannot sense you" is
        //     always less perception than vanilla, so it is always safe, however old it is.
        //   - A POSITIVE cached answer decays. "SoM says this creature CAN sense you" is an
        //     assertion, and an assertion SoM has not re-measured for long enough stops being one.
        //
        // Past the expiry the answer becomes FALSE - not "no opinion". That is the counter-
        // intuitive step and it is deliberate: "no opinion" runs vanilla's uncapped 20 Hz raycast
        // (facts §2.8), which is both more expensive and more perceptive than the answer being
        // withheld. False is the only reading that is cheaper AND at or below the vanilla floor.

        /// <summary>
        /// Seconds a positive answer is trusted completely. Sized against vanilla's own tolerance
        /// for a stale sight answer: <c>StealthConfigModel.AlertedLosRecheckInterval</c> is 0.5 s
        /// and SoM already reuses a line-of-sight result for that long on an alerted track, so a
        /// starved positive is no staler than a healthy one inside this window.
        /// </summary>
        public const float AnswerGraceSeconds = 0.5f;

        /// <summary>
        /// Seconds after which a positive answer is dropped and SoM answers false instead.
        ///
        /// This is the hard bound on how long SoM will claim a sense it has not measured. It is
        /// short enough to be under every behavioural horizon in the model (the shortest,
        /// <c>SearchDuration</c>, is 4 s) so a starved creature loses its target rather than
        /// hallucinating one, and long enough to cover several missed laps at the warned-about
        /// sweep period of <see cref="LapWarnPeriod"/>.
        /// </summary>
        public const float AnswerExpirySeconds = 1.5f;

        /// <summary>
        /// Confidence in a cached positive of age <paramref name="trackAge"/> seconds: 1 inside the
        /// grace, ramping linearly to 0 at the expiry. For the HUD and for any consumer that wants
        /// to fade rather than switch. A negative age (the clock restarted under a world reload)
        /// reads as fully confident rather than as an error, because the answer itself is from the
        /// current session or it is not there at all.
        /// </summary>
        public static float AnswerConfidence(float trackAge)
        {
            // NaN is "never measured", and it is tested first because every comparison against it
            // is false - written the other way round the ramp below would fall through to a
            // confident answer for an age that does not exist.
            if (float.IsNaN(trackAge)) return 0f;
            if (trackAge <= AnswerGraceSeconds) return 1f;
            if (trackAge >= AnswerExpirySeconds) return 0f;

            return 1f - (trackAge - AnswerGraceSeconds) / (AnswerExpirySeconds - AnswerGraceSeconds);
        }

        /// <summary>
        /// Whether a POSITIVE cached answer of this age may still be asserted. Negative answers do
        /// not go through here: they never expire.
        /// </summary>
        public static bool PositiveIsTrustworthy(float trackAge)
        {
            // NaN is the "never evaluated" shape and answers false, which is the safe direction.
            return !float.IsNaN(trackAge) && trackAge < AnswerExpirySeconds;
        }

        /// <summary>Track-shaped overload, so a patch body does not have to know that the age is
        /// measured from <see cref="Track.LastEvalTime"/>. A track with a zero stamp has never been
        /// evaluated and can hold no positive worth asserting.</summary>
        public static bool PositiveIsTrustworthy(in Track trk, float now)
        {
            if (trk.LastEvalTime <= 0f) return false;
            return PositiveIsTrustworthy(now - trk.LastEvalTime);
        }

        // =============================================================================
        // MEASUREMENT
        // =============================================================================

        /// <summary>Frames opened since the last <see cref="Reset"/>.</summary>
        public static long FramesTotal { get; private set; }

        /// <summary>Full creature evaluations performed since the last <see cref="Reset"/>.</summary>
        public static long EvaluationsTotal { get; private set; }

        /// <summary>Visits that were due but were declined for want of budget.</summary>
        public static long StarvedTotal { get; private set; }

        /// <summary>Cached positives dropped for exceeding <see cref="AnswerExpirySeconds"/>.</summary>
        public static long ExpiredAnswersTotal { get; private set; }

        /// <summary>Completed cursor laps.</summary>
        public static long LapsTotal { get; private set; }

        /// <summary>Wall-clock seconds taken by the most recent lap, or 0 before the first.</summary>
        public static float LastSweepPeriod { get; private set; }

        /// <summary>
        /// Exponentially smoothed lap period - the "measured full-sweep period" of the acceptance
        /// criterion. Smoothed rather than raw so that one hitched lap does not trip the warning
        /// and, more importantly, so that a genuinely overloaded scheduler cannot hide behind one
        /// fast lap.
        /// </summary>
        public static float MeasuredSweepPeriod { get; private set; }

        /// <summary>Evaluations performed during the most recent completed lap.</summary>
        public static int LastLapEvaluations { get; private set; }

        /// <summary>Starved visits during the most recent completed lap.</summary>
        public static int LastLapStarved { get; private set; }

        /// <summary>Whether the last completed lap was over <see cref="LapWarnPeriod"/>. Read by
        /// the HUD and by anything else that wants to say "SoM is running behind" without waiting
        /// for the throttled log line.</summary>
        public static bool SweepBehind { get; private set; }

        /// <summary>Seconds between repeats of the "sweep is falling behind" warning. A scheduler
        /// that is behind is behind on every lap, and an unthrottled warning at ten laps a second
        /// would bury the log it is trying to draw attention to.</summary>
        public const float WarnThrottleSeconds = 30f;

        private const float SweepSmoothing = 0.25f;

        private static long _lapStartTicks = -1L;
        private static int _lapEvaluations;
        private static int _lapStarved;
        private static bool _lapHadHitch;
        private static float _lastWarnTime = float.NegativeInfinity;

        /// <summary>Records one full evaluation. Counted rather than timed individually: timing
        /// each one would double the stopwatch traffic to measure a number the frame budget already
        /// bounds.</summary>
        public static void NoteEvaluation()
        {
            EvaluationsTotal++;
            _lapEvaluations++;
        }

        /// <summary>Records a visit that was due and was declined for want of budget. This is the
        /// number that tells you the budget is binding; <see cref="ExpiredAnswersTotal"/> tells you
        /// it has started to cost perception.</summary>
        public static void NoteStarvedVisit()
        {
            StarvedTotal++;
            _lapStarved++;
        }

        /// <summary>Records one cached positive dropped by the answer horizon.</summary>
        public static void NoteExpiredAnswer() => ExpiredAnswersTotal++;

        /// <summary>
        /// Closes a cursor lap and measures it. <paramref name="creatures"/> and
        /// <paramref name="players"/> are passed in for the warning text - a warning that says only
        /// "the sweep is slow" costs a support round trip to find out what it was sweeping.
        ///
        /// <paramref name="now"/> is the scheduler clock and is used only to throttle the warning;
        /// the PERIOD itself is measured on the stopwatch, because a lap measured in <c>Time.time</c>
        /// would read as instant across a pause and as long across a slow-motion effect.
        /// </summary>
        public static void NoteLapComplete(int creatures, int players, float now)
        {
            LapsTotal++;

            long ticks = _clock.ElapsedTicks;

            if (_lapStartTicks < 0L)
            {
                // First lap of the session: there is no previous boundary to measure from, so it is
                // opened rather than measured. Reporting a period here would report the time since
                // process start.
                _lapStartTicks = ticks;
                _lapEvaluations = 0;
                _lapStarved = 0;
                _lapHadHitch = false;
                return;
            }

            float seconds = (float)((ticks - _lapStartTicks) * _msPerTick * 0.001);
            _lapStartTicks = ticks;

            LastSweepPeriod = seconds;
            LastLapEvaluations = _lapEvaluations;
            LastLapStarved = _lapStarved;

            bool hitched = _lapHadHitch;
            _lapEvaluations = 0;
            _lapStarved = 0;
            _lapHadHitch = false;

            if (hitched) return;

            MeasuredSweepPeriod = MeasuredSweepPeriod <= 0f
                ? seconds
                : MeasuredSweepPeriod + (seconds - MeasuredSweepPeriod) * SweepSmoothing;

            SweepBehind = MeasuredSweepPeriod > LapWarnPeriod;
            if (!SweepBehind) return;

            if (now - _lastWarnTime < WarnThrottleSeconds) return;
            _lastWarnTime = now;

            ShadowsOfMidgard.Log?.LogWarning(
                $"[SoM][Budget] the evaluation sweep is falling behind: measured full-sweep period " +
                $"{MeasuredSweepPeriod:F3}s against a {TargetLapPeriod:F2}s target " +
                $"(warning threshold {LapWarnPeriod:F2}s). {creatures} creatures, {players} players, " +
                $"{LastLapEvaluations} evaluations and {LastLapStarved} starved visits on the last lap, " +
                $"frame allowance {FrameLimitMs:F2}ms. SoM is answering from its last measurement with a " +
                $"decay-toward-false horizon of {AnswerExpirySeconds:F1}s - it is NOT handing perception " +
                $"back to vanilla, which would cost more and perceive more. Further reports suppressed " +
                $"for {WarnThrottleSeconds:F0}s.");
        }

        /// <summary>One line for the periodic <c>LogPerformance</c> dump. Allocates; diagnostic path
        /// only.</summary>
        public static string DebugSummary()
        {
            return $"[SoM][Budget] frames={FramesTotal} laps={LapsTotal} sweep={MeasuredSweepPeriod:F3}s " +
                   $"(last {LastSweepPeriod:F3}s, target {TargetLapPeriod:F2}s) allowance={FrameLimitMs:F2}ms " +
                   $"prelude={PreludeMs:F2}ms evals={EvaluationsTotal} starved={StarvedTotal} " +
                   $"expired={ExpiredAnswersTotal} behind={SweepBehind}";
        }

        /// <summary>
        /// Drops every measurement and reopens the clock. Called on world unload and plugin
        /// teardown, alongside the registries' own <c>Clear</c>.
        ///
        /// The lap anchor above all: a lap boundary carried across a loading screen would measure
        /// the loading screen and warn about it, once, for no reason.
        /// </summary>
        public static void Reset()
        {
            _frameStartTicks = _clock.ElapsedTicks;
            _frameLimitMs = MinFrameBudgetMs;
            FrameHitched = false;
            PreludeMs = 0f;

            FramesTotal = 0;
            EvaluationsTotal = 0;
            StarvedTotal = 0;
            ExpiredAnswersTotal = 0;
            LapsTotal = 0;

            LastSweepPeriod = 0f;
            MeasuredSweepPeriod = 0f;
            LastLapEvaluations = 0;
            LastLapStarved = 0;
            SweepBehind = false;

            _lapStartTicks = -1L;
            _lapEvaluations = 0;
            _lapStarved = 0;
            _lapHadHitch = false;
            _lastWarnTime = float.NegativeInfinity;
        }
    }
}
