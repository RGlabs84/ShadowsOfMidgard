using System;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// One line-of-sight answer, with every term that produced it.
    ///
    /// WHY A STRUCT WITH SEVEN FIELDS RATHER THAN A BOOL. Vanilla's sight test is three separate
    /// rejections stacked on top of each other - the endpoint rule, the view-block raycast and the
    /// mist gate - and "cannot see" from any one of them is indistinguishable from the others in a
    /// log. That indistinguishability is exactly how the mist gate went missing from all three v2
    /// design documents without anybody noticing: nothing in a bool records that a term was never
    /// consulted. Reporting the terms makes the omission visible, and it is what lets
    /// <see cref="PositiveAssertable"/> exist at all.
    ///
    /// Returned by value, always freshly constructed (cross-cutting rule 10).
    /// </summary>
    public struct LosSample
    {
        /// <summary>
        /// The answer: nothing on the view-block mask lies between the endpoints AND the mist gate
        /// did not veto it. This is the value that goes into <see cref="Track.HadLos"/>.
        /// </summary>
        public bool Clear;

        /// <summary>The view-block raycast alone (vanilla L4614), before the mist gate.</summary>
        public bool RayClear;

        /// <summary><c>ParticleMist.IsMistBlocked</c> answered "blocked" (vanilla L4618).</summary>
        public bool MistBlocked;

        /// <summary>
        /// Whether the mist gate was actually evaluated. False is normal and means one of: the ray
        /// was already blocked (vanilla returns before the gate too), the creature has
        /// <c>m_mistVision</c>, or <see cref="VanillaBind.MistGateAvailable"/> is false on this
        /// build. Only the third of those is a degradation, and <see cref="PositiveAssertable"/> is
        /// what carries it.
        /// </summary>
        public bool MistSampled;

        /// <summary>
        /// Whether a POSITIVE result may be written into vanilla's <c>__result</c> and the original
        /// skipped.
        ///
        /// It is the mist-gate degradation policy that <see cref="VanillaBind"/> already froze for
        /// the whole mod (see the ParticleMist row): SoM answering "cannot see" is always &lt;=
        /// vanilla and is always safe to short-circuit, but SoM answering "can see" is only safe
        /// when SoM evaluated every term vanilla evaluates. Lose the mist gate and a positive result
        /// becomes "no opinion" (rule 9), the original runs, and vanilla applies its own mist check.
        /// The floor stays exactly vanilla - neither more nor less.
        ///
        /// Always true for a negative result, so a patch that only ever suppresses sight can ignore
        /// this field entirely.
        /// </summary>
        public bool PositiveAssertable;

        /// <summary>Whether a physics raycast was actually fired. False when the answer was reused
        /// inside the alerted recheck period, or when <c>SoM_IgnoreLoS</c> asserted it.</summary>
        public bool Cast;

        /// <summary>Observer-side endpoint: the creature's eye point (vanilla L4582).</summary>
        public Vector3 From;

        /// <summary>Target-side endpoint, and the SAME point handed to the mist gate (vanilla
        /// L4615/L4618): <c>IsCrouching() ? GetCenterPoint() : m_eye.position</c>.</summary>
        public Vector3 To;

        /// <summary>Which rule produced <see cref="To"/>. <c>None</c> means there was no resolvable
        /// target, which is reported as blocked, never as clear.</summary>
        public LosAimPoint Aim;
    }

    /// <summary>
    /// The result of one observer-relative sensing pass, for callers that want more than the two
    /// bits that were written into the <see cref="Track"/>. Everything here is also on the track
    /// except the diagnostic intermediates, which are what make a wrong answer explainable.
    /// </summary>
    public struct PerceptionResult
    {
        /// <summary>
        /// False when SoM took no measurement this pass - no pose, no computed sensing factors, a
        /// dead player, or a ghost/debug-flying one. The track was still decayed and aged (a pass
        /// with no measurement must not FREEZE the give-up timers; freezing is more perception, not
        /// less), but nothing here except <see cref="Detection"/> means anything.
        /// </summary>
        public bool Evaluated;

        public bool CanSee;
        public bool CanHear;

        /// <summary><c>CanSee || CanHear</c>, matching vanilla's static CanSenseTarget (L4529).</summary>
        public bool Sensed;

        /// <summary>Mirror of <see cref="LosSample.PositiveAssertable"/>; see there.</summary>
        public bool SightAssertable;

        /// <summary>Root-to-root distance, the same measurement vanilla makes at L4597.</summary>
        public float Distance;

        /// <summary>Visibility after concealment, distance falloff and the cone.</summary>
        public float AdjustedVisibility;

        /// <summary>Noise after distance falloff.</summary>
        public float AdjustedNoise;

        public float Confidence;
        public float Detection;
        public LosSample Los;

        /// <summary>
        /// The close-quarters rule applied to this pair: Engaged, clear line, within
        /// <c>CloseQuartersRange</c> and inside vanilla's own sight reach. When true,
        /// <see cref="CanSee"/> is true whatever <see cref="AdjustedVisibility"/> says - this is
        /// the field that explains a sighting the visibility figure alone cannot.
        /// </summary>
        public bool CloseQuarters;
    }

    /// <summary>
    /// =====================================================================================
    /// OBSERVER-RELATIVE PERCEPTION. The half of the sensing model that depends on WHO IS LOOKING.
    /// =====================================================================================
    ///
    /// <see cref="PlayerProfile"/> owns everything intrinsic to a player - visibility, noise,
    /// hiding, camouflage - computed once per player per tick. This file owns the rest: distance
    /// falloff, the field-of-view cone, the line-of-sight cast, the mist gate, and the integration
    /// of all of it into one creature's <see cref="Track"/> for one player. That is roughly fifteen
    /// flops plus one raycast per (creature, player) pair, and it is the irreducible part.
    ///
    /// -------------------------------------------------------------------------------------
    /// THE BUG THIS FILE EXISTS TO NOT HAVE. READ THIS BEFORE CHANGING THE LOS BLOCK.
    /// -------------------------------------------------------------------------------------
    /// v1 <c>Systems/StealthBrain/SensingEvaluator.cs:37</c> read:
    ///
    ///     bool ignoreLoS = data.CurrentState &gt;= VanillaAlertness.Alerted;
    ///     decision.CanSee = (hasLOS || ignoreLoS) &amp;&amp; adjustedVis &gt; cfg.VisionThreshold;
    ///
    /// (v1 computed <c>hasLOS</c> unconditionally and was, in fact, correct - the latch below is
    /// the shape TWO of the three v2 design documents proposed, each justifying it with a comment
    /// asserting that vanilla ignores LOS when alerted. It does not.)
    ///
    /// Vanilla's <c>CanSeeTarget</c>, verbatim (API-CORRECTIONS; decompile L4596-4625):
    ///
    ///     if (!alerted &amp;&amp; Vector3.Angle(target.transform.position - me.position, me.forward) &gt; viewAngle)
    ///         return false;                                            // the ONLY use of `alerted`
    ///     Vector3 vector = (target.IsCrouching() ? target.GetCenterPoint() : target.m_eye.position);
    ///     Vector3 vector2 = vector - eyePoint;
    ///     if (Physics.Raycast(eyePoint, vector2.normalized, vector2.magnitude, m_viewBlockMask))
    ///         return false;                                            // UNCONDITIONAL
    ///     if (!mistVision &amp;&amp; ParticleMist.IsMistBlocked(eyePoint, vector))
    ///         return false;                                            // also unconditional
    ///     return true;
    ///
    /// <c>alerted</c> gates the FOV cone and NOTHING else. Skipping the cast because a track is
    /// Alerted is a LATCH, not a one-off: the LOS bit never refreshes, so "can see" degenerates to
    /// a pure distance/visibility test, which keeps detection pinned at maximum, which keeps the
    /// state at Alerted, which keeps the cast skipped. There is no exit but leaving visual range.
    /// A player who alerts a greydwarf, runs indoors, shuts the door and crouches is still seen
    /// through the wall - and because <c>MonsterAI.UpdateTarget</c> keeps resetting
    /// <c>m_timeSinceSensedTargetCreature</c>, vanilla's own 30 s give-up never fires either.
    ///
    /// SO: THIS FILE ALWAYS CASTS. An alerted track may cast on a LONGER PERIOD
    /// (<see cref="StealthConfigModel.AlertedLosRecheckInterval"/>, 0.5 s) carrying the previous
    /// answer in <see cref="Track.HadLos"/> / <see cref="Track.LastLosCheckTime"/> - a bounded rate
    /// limit, never a skip. The ONE sanctioned skip is the explicit <c>SoM_IgnoreLoS</c> directive.
    ///
    /// -------------------------------------------------------------------------------------
    /// THE OMISSION THIS FILE EXISTS TO NOT HAVE.
    /// -------------------------------------------------------------------------------------
    /// A prefix that sets <c>__result</c> and returns false skips the original, and therefore skips
    /// vanilla's mist gate at L4618. Every non-<c>m_mistVision</c> creature in the Mistlands would
    /// then see through mist whenever SoM holds an opinion - in the one biome where sight-blocking
    /// IS the mechanic. <c>grep -i mist</c> returned zero hits in all three design documents.
    ///
    /// SO: THE MIST GATE IS SAMPLED ON EVERY PATH THROUGH THIS FILE THAT PRODUCES A "CLEAR". There
    /// is deliberately exactly one place where <see cref="LosSample.Clear"/> is assigned
    /// (<see cref="SampleCore"/>) so that property is auditable by reading one method. It may only
    /// ever contribute "blocked", never "clear", and it uses the SAME two points as the raycast.
    ///
    /// -------------------------------------------------------------------------------------
    /// WHERE THE GEOMETRY COMES FROM. There is one implementation of each endpoint rule:
    ///   - target side: <see cref="RaycastUtils.GetAimPoint"/> (via <see cref="PlayerProfile.AimPoint"/>,
    ///     which PlayerRegistry refreshes through that same method every tick).
    ///   - observer side: <see cref="ObserverEyePoint"/> below - vanilla casts FROM the observer's
    ///     eye always, and only aims AT a crouching target's centre. The two rules are not the same
    ///     rule and must not be merged.
    ///   - mask: <see cref="LayerMasks.ViewBlock"/>, cross-checked against vanilla's own
    ///     <c>BaseAI.m_viewBlockMask</c> rather than hand-copied.
    /// A few centimetres or one layer of divergence is enough to make SoM and vanilla disagree
    /// about the same doorway, which looks like nothing in a log and like a flickering creature in
    /// play.
    ///
    /// THREADING. Main thread only. Every entry point reads Unity transforms and physics.
    ///
    /// EXCEPTIONS. Nothing here is <c>Runtime.Guard</c>-wrapped, because these methods return
    /// values and a closure per call is a heap allocation on a path that runs at 20 Hz per
    /// target-holding creature. Every vanilla dereference is guarded individually instead; callers
    /// reached from a patch body still wrap their own call site.
    /// </summary>
    public static class Perception
    {
        // =============================================================================
        // THE SHARED LOS HELPER
        // =============================================================================
        // Everything that asks "is there a clear line from this creature to that player" lands
        // here: the sensing pass below, the CanSeeTarget prefix in the patch layer (WP-7), and any
        // diagnostic. One implementation, one set of endpoints, one mask, one mist gate.
        //
        // NOTE ON AwarenessSystem.HasLineOfSight. The frozen v1 surface in Compat/LegacyAwareness.cs
        // keeps its own entry point on purpose: v1 documented it as the RAW GEOMETRIC TEST - no
        // range, no cone, no visibility, no mist - and external mods compiled against that meaning.
        // It routes through the same RaycastUtils cast and the same aim-point rule as this file, so
        // the geometry cannot drift; it simply answers a smaller question. Do not "unify" them by
        // adding the mist gate there - that would silently change a frozen public answer.

        /// <summary>
        /// The observer-side endpoint of a line-of-sight cast: vanilla's
        /// <c>m_character.m_eye.position</c> (L4582), the exact point <c>BaseAI.CanSeeTarget</c>
        /// casts from.
        ///
        /// Vanilla dereferences the eye transform unguarded (<c>Character.GetEyePoint()</c> is a
        /// bare <c>m_eye.position</c>) and throws for a prefab that lacks one. SoM runs inside patch
        /// prefixes where a throw propagates into <c>FindEnemy</c>, so it degrades the way
        /// RaycastUtils documents for the target side - collider centre, then root transform.
        /// Seeing that degradation means a creature prefab is malformed; no vanilla prefab is.
        /// </summary>
        public static Vector3 ObserverEyePoint(Character observer)
        {
            // Unity's overloaded ==, so a destroyed wrapper is caught as well as a null reference.
            if (observer == null) return Vector3.zero;

            Transform eye = observer.m_eye;
            if (eye != null) return eye.position;

            CapsuleCollider col = observer.GetCollider();
            if (col != null) return col.bounds.center;

            return observer.transform.position;
        }

        /// <summary>
        /// Whether SoM's mist model is complete enough for a POSITIVE sight answer to be pushed
        /// into vanilla. The patch layer calls this before short-circuiting a "can see"; see
        /// <see cref="LosSample.PositiveAssertable"/> for the full reasoning.
        /// </summary>
        public static bool MayAssertPositiveSight(bool mistVision)
            => mistVision || VanillaBind.MistGateAvailable;

        /// <summary>
        /// A fresh line-of-sight sample from <paramref name="eyePoint"/> to
        /// <paramref name="target"/>, aimed at exactly the point vanilla aims at and gated by the
        /// mist check exactly where vanilla gates it.
        ///
        /// This is the entry point for the patch layer, which is handed a <c>Character</c> and a
        /// <c>Vector3</c> by Harmony and has no track in hand. Callers that DO have a track want
        /// <see cref="RefreshLineOfSight"/> instead, which adds the alerted recheck period.
        ///
        /// <paramref name="mistVision"/> must be the creature's effective value, i.e.
        /// <c>directives.MistVision(baseAi.m_mistVision)</c>, never the raw vanilla field on its
        /// own - a profile may only ever ADD mist vision (see <see cref="Directives.MistVision"/>).
        /// </summary>
        public static LosSample SampleLineOfSight(Vector3 eyePoint, Character target, bool mistVision)
        {
            LosAimPoint aim;
            Vector3 to = RaycastUtils.GetAimPoint(target, out aim);
            return SampleCore(eyePoint, to, aim, mistVision, skipRay: false);
        }

        /// <summary>
        /// Refreshes this creature's line of sight to this player, honouring the alerted recheck
        /// period and the <c>SoM_IgnoreLoS</c> directive, and writes the answer into the track.
        /// Returns <see cref="LosSample.Clear"/>.
        ///
        /// THE RECHECK PERIOD IS A RATE LIMIT, NOT A SKIP. An UNALERTED track casts on every
        /// evaluation, exactly as vanilla does. An ALERTED track reuses <see cref="Track.HadLos"/>
        /// for at most <see cref="StealthConfigModel.AlertedLosRecheckInterval"/> seconds and then
        /// genuinely re-casts. The staleness is bounded and configurable, so there is no latch: a
        /// player who shuts a door behind an alerted creature is unseen within half a second, and
        /// detection then decays normally. Raising the interval makes an alerted creature slower to
        /// notice the door; it never makes it blind to the fact.
        ///
        /// The period is applied PER PLAYER, off the track's own stamp, so a creature chasing A does
        /// not have its LOS to B refreshed as a side effect of looking at A.
        /// </summary>
        public static bool RefreshLineOfSight(CreatureState cs, in PlayerProfile p, in Directives dir,
                                              ref Track trk, float now, out LosSample sample)
        {
            sample = default(LosSample);

            // Nothing resolvable is reported as BLOCKED, never as clear: vanilla returns false for
            // a null target at L4587 and the failure floor is vanilla (rule 8). A negative answer is
            // always assertable.
            if (cs == null || !cs.Alive || p == null || !p.PoseValid || p.AimRule == LosAimPoint.None)
            {
                sample.PositiveAssertable = true;
                trk.HadLos = false;
                trk.LastLosCheckTime = now;
                return false;
            }

            // Directives is a non-readonly struct, so every METHOD call on an `in` parameter makes
            // the compiler emit a defensive copy. Field reads do not. Copying once here turns five
            // hidden copies per evaluation into one visible one.
            Directives d = dir;

            // Vanilla's own per-creature opt-out, ORed with the profile's. Never overridden - a
            // profile that could turn m_mistVision OFF would hide a vanilla behaviour.
            bool mistVision = d.MistVision(cs.Ai != null && cs.Ai.m_mistVision);

            Vector3 eye = ObserverEyePoint(cs.Creature);

            // p.AimPoint is PlayerRegistry's per-tick resolution of vanilla's endpoint rule through
            // RaycastUtils.GetAimPoint - the same single implementation SampleLineOfSight uses. It
            // is read rather than recomputed because it is player-intrinsic: six creatures looking
            // at one player would otherwise resolve the identical ternary six times.
            Vector3 to = p.AimPoint;
            LosAimPoint aim = p.AimRule;

            if (d.IgnoreLoS)
            {
                // THE ONE SANCTIONED SKIP (cross-cutting rule 1). Nothing may infer this; it is an
                // explicit statement by another mod that this creature's sight is not blocked by
                // geometry, and Directives is explicit that such a key is allowed to produce more
                // perception than vanilla because a human opted in.
                //
                // It skips the RAYCAST, not the mist gate. The key documents itself as "skip the
                // line-of-sight raycast", the mist gate is a separate vanilla test with a separate
                // SoM knob (AIProfile.MistVision) for a consumer who wants immunity to it, and
                // keeping them orthogonal means there is NO path through this file where the mist
                // gate is skipped - which is the property rule 2 is trying to establish and is what
                // makes it auditable by reading SampleCore alone.
                sample = SampleCore(eye, to, aim, mistVision, skipRay: true);
            }
            else
            {
                float period = SOMConfig.Active.AlertedLosRecheckInterval;
                bool alerted = trk.State >= VanillaAlertness.Alerted;
                float age = now - trk.LastLosCheckTime;

                // age < 0 catches Time.time restarting at zero on a world reload, which would
                // otherwise make a carried-over stamp look infinitely fresh.
                bool due = !alerted || period <= 0f || age >= period || age < 0f;

                if (!due)
                {
                    // Reuse, and say so. Cast=false is the flag a profiler or a bug report needs to
                    // tell "SoM cast and it was clear" from "SoM is still holding last time's answer".
                    sample.From = eye;
                    sample.To = to;
                    sample.Aim = aim;
                    sample.Cast = false;
                    sample.RayClear = trk.HadLos;
                    sample.Clear = trk.HadLos;
                    sample.PositiveAssertable = !trk.HadLos || MayAssertPositiveSight(mistVision);
                    return trk.HadLos;
                }

                sample = SampleCore(eye, to, aim, mistVision, skipRay: false);
            }

            trk.HadLos = sample.Clear;
            trk.LastLosCheckTime = now;

            // Gated inside the debugger (transition-keyed and throttled); the guard here only avoids
            // resolving p.Player when debug is off.
            if (StealthDebugger.AIDebugEnabled)
                StealthDebugger.LogLineOfSight(cs.Creature, p.Player, sample.Clear, sample.From, sample.To, sample.Aim);

            return sample.Clear;
        }

        /// <summary>
        /// The one place <see cref="LosSample.Clear"/> is decided, in vanilla's own order: endpoint,
        /// then view-block raycast, then mist gate. Every public LOS entry point in the mod funnels
        /// through here, which is what makes "the mist gate is never skipped" checkable by reading
        /// twenty lines instead of auditing every call site.
        /// </summary>
        private static LosSample SampleCore(Vector3 from, Vector3 to, LosAimPoint aim,
                                            bool mistVision, bool skipRay)
        {
            LosSample s = default(LosSample);
            s.From = from;
            s.To = to;
            s.Aim = aim;

            // No target-side endpoint at all. Blocked, and assertable as such.
            if (aim == LosAimPoint.None)
            {
                s.PositiveAssertable = true;
                return s;
            }

            if (skipRay)
            {
                s.Cast = false;
                s.RayClear = true;   // asserted by SoM_IgnoreLoS, not measured
            }
            else
            {
                s.Cast = true;
                s.RayClear = RaycastUtils.HasLineOfSight(from, to);
            }

            // Vanilla runs the mist gate AFTER the raycast and only when the ray was clear (it has
            // already returned otherwise), gated solely on mistVision. Same order, same points -
            // `to` is the identical vector vanilla passes as `vector` at L4618.
            //
            // WHEN THE GATE IS UNAVAILABLE (a future build renamed ParticleMist.IsMistBlocked) the
            // three candidate fallbacks are: treat mist as blocking nothing, which is MORE
            // perception than vanilla and forbidden by rule 8; treat mist as always blocking, which
            // is safe but blinds every creature in every biome to fix a Mistlands term; or keep
            // SoM's negative answers and defer its POSITIVE ones to vanilla. VanillaBind's
            // ParticleMist row already froze the third for the whole mod, and PositiveAssertable
            // below is its implementation. The direction that produces less perception is preserved
            // where it actually matters - at the boundary with vanilla, where a deferred positive
            // means the original runs and vanilla applies its own mist check, so the floor is
            // exactly vanilla. SoM's internal brain keeps its slightly optimistic detection, which
            // can never escape into a __result on its own.
            if (s.RayClear && !mistVision && VanillaBind.MistGateAvailable)
            {
                s.MistSampled = true;

                // Null-safe in vanilla (returns false with no ParticleMist instance) and it early-outs
                // on "no active mist" and on endpoints closer than 10 m, so this is cheap off-biome.
                s.MistBlocked = ParticleMist.IsMistBlocked(from, to);
            }

            s.Clear = s.RayClear && !s.MistBlocked;
            s.PositiveAssertable = !s.Clear || MayAssertPositiveSight(mistVision);
            return s;
        }

        // =============================================================================
        // THE SENSING PASS
        // =============================================================================

        /// <summary>
        /// Evaluates one (creature, player) pair and integrates the answer into
        /// <paramref name="trk"/>. This is the per-pair half of the sensing model; the per-player
        /// half is already done and sitting on <paramref name="p"/>.
        ///
        /// The arithmetic is v1 <c>SensingEvaluator.EvaluateSensing</c> term for term, with five
        /// changes and no others:
        ///   - the four intrinsic factors come off <see cref="PlayerProfile"/> instead of being
        ///     recomputed per observer (they contain no observer-dependent input, survey §0);
        ///   - ranges, cone, gain and decay are routed through the <see cref="Directives"/> helpers
        ///     rather than read straight off the config, so a sibling mod's per-creature dials apply;
        ///   - the LOS latch is gone (see the type comment);
        ///   - the cone applies only while the pair is below Alerted, as vanilla's does;
        ///   - an Engaged pair at close quarters is seen whatever its visibility
        ///     (<see cref="CloseQuartersSight"/>).
        ///
        /// <paramref name="trk"/> MUST be the track for <paramref name="p"/>; the pairing is checked
        /// rather than assumed, because writing one player's sensing into another player's track is
        /// silent and undiagnosable.
        ///
        /// <paramref name="dt"/> is seconds since this PAIR was last evaluated, not since the last
        /// frame - the scheduler tiers by distance, so the two differ by a factor of ten for a
        /// distant creature and detection would integrate at the wrong rate if the frame delta were
        /// used.
        /// </summary>
        public static PerceptionResult Evaluate(CreatureState cs, in PlayerProfile p, in Directives dir,
                                                ref Track trk, float dt, float now)
        {
            PerceptionResult r = default(PerceptionResult);

            // A default result is "SoM has no opinion", and a no-opinion sight answer is trivially
            // assertable because it is negative.
            r.SightAssertable = true;
            r.Los.PositiveAssertable = true;

            if (cs == null || !cs.Alive || p == null) return r;

            // Never touch a track that does not belong to this player. Zero is not a player identity
            // (Player.GetPlayerID() returns 0 for an invalid ZNetView) and TrackTable refuses to
            // create one, so a zero here means the caller handed us a slot it should have filtered.
            if (trk.PlayerId == 0L || trk.PlayerId != p.PlayerId) return r;

            StealthConfigModel cfg = SOMConfig.Active;

            // One deliberate copy instead of five compiler-inserted ones - see RefreshLineOfSight.
            Directives d = dir;

            // A negative or NaN dt would run detection backwards or poison it permanently (every
            // comparison against NaN is false, so a NaN detection level never trips a threshold
            // again and never decays out). Clamping to zero costs one evaluation, not a session.
            if (float.IsNaN(dt) || dt < 0f) dt = 0f;

            // Stamp before any early return. LastEvalTime is TrackTable's eviction key, and a track
            // we visited but could not measure must not read as the stalest thing in the table -
            // that would evict the player standing right in front of the creature in a crowd.
            trk.LastEvalTime = now;

            // -----------------------------------------------------------------------------
            // NO MEASUREMENT AVAILABLE
            // -----------------------------------------------------------------------------
            // SensesValid false means the four factors have never been computed for this player,
            // and PlayerProfile is explicit that its defaults are a floor, not a measurement.
            // IsPerceivable false means dead or no known pose.
            //
            // The track is DECAYED and AGED rather than left alone. Skipping the integration
            // entirely would freeze TimeSinceSeen, and every give-up and search-expiry comparison
            // downstream is written against it - a frozen timer is a creature that remembers you
            // forever, which is more perception, not less.
            if (!p.IsPerceivable || !p.SensesValid)
            {
                NoMeasurement(ref trk, in d, cfg, dt, ref r);
                ApplyForceAlert(ref trk, in d);
                return r;
            }

            // -----------------------------------------------------------------------------
            // VANILLA'S HARD REJECTS THAT SoM'S MODEL DOES NOT OTHERWISE REPRODUCE
            // -----------------------------------------------------------------------------
            // Vanilla rejects a debug-flying or ghosted player outright, in BOTH CanSeeTarget
            // (L4594) and CanHearTarget (L4559), before anything else. A prefix that answers from
            // SoM's own model deletes those two lines, so an admin in ghost mode would be chased by
            // every SoM-driven creature on the server. Reading the same two methods off the same
            // Player object is exact vanilla parity, including the fact that both read local,
            // unreplicated fields and therefore answer false for a remote player - vanilla has the
            // identical limitation at the identical call site.
            //
            // DELIBERATELY NOT REPRODUCED HERE, and why:
            //   - the m_viewRange / m_hearRange ceilings. Gating on them would cap SoM's ranges at
            //     vanilla's, which directly contradicts SoM_SenseRangeMul and AIProfile - the
            //     interop contract explicitly permits a consumer to opt into MORE range than
            //     vanilla (Directives, precedence rules 2 and 4). Rule 8 governs defaults,
            //     fallbacks and missing bindings, not a human's explicit opt-in.
            //   - target.GetStealthFactor() and target.GetNoiseRange(). Both are real vanilla terms
            //     and both are ZDO-backed and remote-safe, and folding them in would also reconnect
            //     SEMan.ModifyStealth / ModifyNoise status effects, which SoM currently ignores
            //     (sensing survey §321-322). They are left out because they are a second, parallel
            //     stealth model layered on top of SoM's, and WP-4's brief is term-for-term parity
            //     with v1 - "known quirks stay, documented, and are fixed in 2.1, one behavioural
            //     variable at a time". This is that documentation. The stealth factor is read in
            //     exactly one place, CloseQuartersSight, and only as a CEILING on that rule - it
            //     never feeds the visibility model.
            Player pl = p.Player;
            if (pl != null && (pl.InDebugFlyMode() || pl.InGhostMode()))
            {
                NoMeasurement(ref trk, in d, cfg, dt, ref r);
                ApplyForceAlert(ref trk, in d);
                return r;
            }

            // -----------------------------------------------------------------------------
            // DISTANCE AND FALLOFF - v1 lines 19-24
            // -----------------------------------------------------------------------------
            // Root position to root position, which is what vanilla measures
            // (Vector3.Distance(target.transform.position, me.position), L4597) and what v1 used.
            // NOT the aim point: that one is the LOS endpoint and nothing else.
            Vector3 obsPos = cs.Tf.position;
            float dist = Vector3.Distance(obsPos, p.Position);
            r.Distance = dist;

            float visualRange = d.VisualRange(cfg.MaxVisualRange);
            float hearingRange = d.HearingRange(cfg.MaxHearingRange);

            // SensingMath owns the one implementation of v1's `1 - Clamp01(dist / range)`, including
            // the guards for the degenerate ranges a Directives multiplier can produce. A second
            // copy here would be a second place for the polarity of those guards to be got wrong -
            // this is the one term in the model whose clamp result is SUBTRACTED, so a "safe" zero
            // out of the clamp becomes full sensitivity at every distance.
            float visFalloff = SensingMath.LinearFalloff(dist, visualRange);
            float hearFalloff = SensingMath.LinearFalloff(dist, hearingRange);

            // vis * (1 - hiding) * (1 - camo) is v1 SensingEvaluator:15, now a property on the
            // profile because none of its three inputs depends on the observer. All three are
            // clamped 0..1 by their own formulas, so v1's absence of a clamp here is preserved.
            float adjustedVis = p.EffectiveVisibility * visFalloff;

            // v1 applied no concealment to noise - hiding and camo are visual. Preserved.
            float adjustedNoise = p.Noise * hearFalloff;

            // -----------------------------------------------------------------------------
            // FIELD OF VIEW - v1 lines 26-35
            // -----------------------------------------------------------------------------
            // A DELIBERATE DIVERGENCE FROM VANILLA, NOT A MISREADING OF IT. Vanilla HARD-REJECTS a
            // target outside the cone unless the creature is alerted (L4608). v1 instead attenuates
            // visibility to at most a tenth outside the cone, so a creature has a vestigial sense of
            // something moving behind it, and SoM keeps that. It is carried forward as a design
            // choice; the next reader should not "fix" it back to vanilla's hard reject.
            //
            // It is safe under rule 8 with shipped values: the peripheral factor caps at 0.1, and
            // adjustedVis is at most 1, so peripheral sight tops out at 0.1 against a
            // VisionThreshold of 0.25 - the branch cannot produce a positive CanSee at all. Lowering
            // VisionThreshold below 0.1 re-opens it, and at that point SoM can see slightly outside
            // a cone where unalerted vanilla cannot. That is the one place this file can exceed
            // vanilla, it takes a deliberate config change to reach, and it is recorded here so the
            // person who makes that change knows what they bought.
            //
            // THE CONE APPLIES ONLY WHILE THIS PAIR IS BELOW ALERTED - vanilla's `!alerted` gate,
            // with the pair's rung standing in for the creature's alert flag. An alerted pair that
            // kept the cone went blind the moment its player stepped past its shoulder, and vanilla
            // will not swing at a target it cannot see (`num3 && canSeeTarget && IsAlerted()`), so a
            // creature mid-fight stopped attacking and walked rings round the last known position.
            // It reads the PAIR's rung, not vanilla's per-creature flag, so a creature fighting one
            // player keeps its blind spot for another sneaking up behind it - still never more than
            // vanilla, which has no blind spot at all once alerted. This gates the cone and nothing
            // else: the LOS cast below stays unconditional (the type comment has the latch that
            // gating it produced).
            if (trk.State < VanillaAlertness.Alerted)
            {
                Vector3 delta = p.Position - obsPos;

                // Coincident positions have no direction. Aiming along the creature's own forward
                // makes dot = 1, i.e. dead ahead, which is the correct reading for a player standing
                // inside the creature; normalizing a zero vector would give (0,0,0) and dot = 0.
                Vector3 dirToPlayer = delta.sqrMagnitude > 1e-8f ? delta.normalized : cs.Tf.forward;

                float dot = Vector3.Dot(cs.Tf.forward, dirToPlayer);
                float fovThreshold = Mathf.Cos(d.ConeHalfAngle(cfg.VisionConeHalfAngle) * Mathf.Deg2Rad);

                if (dot < fovThreshold)
                {
                    // v1: Clamp01((dot - (-1)) / (fovThreshold - (-1))) * 0.1f.
                    // The denominator is zero only for an omnidirectional creature (half angle 180
                    // => fovThreshold -1), which cannot enter this branch anyway since dot >= -1 -
                    // except for the exact-equality case, where v1 computed 0/0 and produced a NaN
                    // that would propagate silently through every downstream comparison. Guarding
                    // to zero is the less-perception direction and is unreachable in practice.
                    float denom = fovThreshold + 1f;
                    float peripheralFactor = denom > 1e-6f ? SensingMath.Clamp01((dot + 1f) / denom) * 0.1f : 0f;
                    adjustedVis *= peripheralFactor;
                }
            }

            // -----------------------------------------------------------------------------
            // LINE OF SIGHT - v1 line 16, restored to unconditional (see the type comment)
            // -----------------------------------------------------------------------------
            LosSample sample;
            bool los = RefreshLineOfSight(cs, in p, in d, ref trk, now, out sample);
            r.Los = sample;
            r.SightAssertable = sample.PositiveAssertable;

            // -----------------------------------------------------------------------------
            // CLOSE QUARTERS
            // -----------------------------------------------------------------------------
            // An ENGAGED pair within cfg.CloseQuartersRange of the creature's body, with a clear
            // line, is seen whatever the light, cover or camouflage. The visibility model alone can
            // put a player below VisionThreshold at arm's length - at night, in shade, in rain -
            // and then vanilla refuses every swing and detection decays until SoM releases the
            // target mid-fight.
            //
            // `los` already carries the raycast AND the mist gate, so walls, shut doors and mist
            // still hide you here. Rule 8 is held by a ceiling rather than a promise: the rule only
            // grants sight inside vanilla's own reach for an alerted creature - see
            // CloseQuartersSight.
            //
            // ENGAGED, NOT ALERTED. An alerted creature is still searching, and a player who keeps
            // still and dark beside it must still be able to hide. Engaged means it already has you.
            bool closeQuarters = los && CloseQuartersSight(cs, pl, in trk, dist, cfg);

            // -----------------------------------------------------------------------------
            // THE TWO ANSWERS - v1 lines 39-41, plus close quarters
            // -----------------------------------------------------------------------------
            bool canSee = los && (closeQuarters || adjustedVis > cfg.VisionThreshold);
            bool canHear = adjustedNoise > cfg.HearingThreshold;

            // -----------------------------------------------------------------------------
            // CONFIDENCE - v1 lines 43-48
            // -----------------------------------------------------------------------------
            // v1 computed this and then dropped it: StealthBrain wrote
            // `decision.Confidence = Clamp01(data.LastConfidence)`, reading the field it was about
            // to write, so LastConfidence shipped as a permanent zero for the whole 1.x line
            // (survey §2). It is stored on the track here because the frozen AwarenessData
            // projection reads it, and that projection is the fix for the always-zero bug.
            //
            // SensingMath.Clamp01, not Mathf's: a threshold configured to 0 divides to +infinity,
            // where Unity's clamp answers 1 (maximum confidence from a broken setting) and SoM's
            // answers 0. Confidence only feeds the frozen AwarenessData projection, so neither is
            // dangerous, but "a garbage input reads as no confidence" is the only version of this
            // that a reader can predict without checking which clamp was used.
            // A close-quarters sighting is certain; the visibility ratio would report a fighter in
            // the dark as barely seen.
            float confidence;
            if (closeQuarters) confidence = 1f;
            else if (canSee) confidence = SensingMath.Clamp01(adjustedVis / (cfg.VisionThreshold * 2f));
            else if (canHear) confidence = SensingMath.Clamp01(adjustedNoise / (cfg.HearingThreshold * 2f));
            else confidence = 0f;

            trk.CanSee = canSee;
            trk.CanHear = canHear;
            trk.SensingConfidence = confidence;

            // -----------------------------------------------------------------------------
            // DETECTION INTEGRATION - v1 lines 50-58
            // -----------------------------------------------------------------------------
            // Routed through the directive helpers so an archetype's DetectionGainMul /
            // DetectionDecayMul apply. Note that decay is negated at the call site exactly as v1
            // did: DetectionDecay is declared as a positive rate and the sign lives here.
            float gain;
            if (canSee) gain = d.DetectionGain(cfg.AlertGain);
            else if (canHear) gain = d.DetectionGain(cfg.SuspicionGain);
            else gain = -d.DetectionDecay(cfg.DetectionDecay);

            // SensingMath.Clamp01 rather than v1's Mathf.Clamp01, and this is the single most
            // important place in the model to get right. Unity's clamp returns NaN unchanged
            // (NaN fails both of its comparisons), and once `Detection + gain * dt` has taken a NaN
            // the track is poisoned permanently: NaN plus anything is NaN, every threshold
            // comparison against NaN is false, so the creature can never leave the state it is in
            // and nothing logs why. SensingMath.Clamp01 exists for exactly this expression and
            // collapses every non-finite value to 0, which is also the less-perception direction.
            trk.Detection = SensingMath.Clamp01(trk.Detection + gain * dt);

            // -----------------------------------------------------------------------------
            // MEMORY OF THE TARGET - v1 lines 60-68
            // -----------------------------------------------------------------------------
            bool sensed = canSee || canHear;
            if (sensed)
            {
                trk.Told = false;   // its own senses now: it may call for help (2.1.0)
                trk.LastKnownPosition = p.Position;
                trk.TimeSinceSeen = 0f;

                // Not a v1 field. TimeSinceSeen is an accumulator that only advances while the pair
                // is being evaluated, which is what the ported evaluators need; this is wall-clock
                // and stays correct across a scheduling gap, a tier change or an ownership handover.
                // It is also what Track.HasEverSeen gates LastKnownPosition on, so failing to stamp
                // it would leave the search behaviour steering at the world origin.
                trk.LastSeenTime = now;
            }
            else
            {
                trk.TimeSinceSeen += dt;
            }

            // -----------------------------------------------------------------------------
            // THE FORCE-ALERT FLOOR
            // -----------------------------------------------------------------------------
            ApplyForceAlert(ref trk, in d);

            r.Evaluated = true;
            r.CanSee = canSee;
            r.CanHear = canHear;
            r.Sensed = sensed;
            r.AdjustedVisibility = adjustedVis;
            r.AdjustedNoise = adjustedNoise;
            r.Confidence = confidence;
            r.Detection = trk.Detection;
            r.CloseQuarters = closeQuarters;

            // Self-gating and transition-keyed inside the debugger; costs one bool test with debug off.
            StealthDebugger.LogDetection(cs.Creature, p.Player, trk.State, trk.Detection);

            return r;
        }

        /// <summary>
        /// Holds a track at <c>Alerted</c> or above while <c>SoM_ForceAlert</c> is set.
        ///
        /// WHERE THIS APPLIES, AND WHY IT IS A STATE FLOOR AND NOT A DETECTION FLOOR. The obvious
        /// implementation - pin <see cref="Track.Detection"/> to 1 - corrupts the integration: the
        /// moment the directive is removed the track holds a detection level it never earned, and
        /// it then decays from maximum instead of resuming from where real sensing had it. The
        /// creature would visibly keep hunting for several seconds after the mod that asked for it
        /// changed its mind. Detection therefore integrates from genuine sensing at all times, and
        /// the directive only raises the RUNG - so removing it drops the creature straight back to
        /// whatever the ladder would have said anyway.
        ///
        /// It is applied at the END of the sensing pass, and it is public because it must be applied
        /// again as the last act of the state ladder (StateEvaluator, WP-5): the ladder runs after
        /// sensing and can lower the state, so a floor applied only here would be overwritten on
        /// every evaluation. It is idempotent and a single field test when the directive is absent,
        /// which is the overwhelming majority of creatures, so calling it twice costs nothing.
        ///
        /// Goes through <see cref="Track.EnterState"/>, never a field assignment: EnterState is the
        /// only thing that zeroes the dwell timer and re-arms the once-per-entry flee roll, and it
        /// no-ops on a re-entry so an unconditional call does not keep resetting the dwell timer.
        /// </summary>
        public static void ApplyForceAlert(ref Track trk, in Directives dir)
        {
            // Field read on an `in` parameter: no defensive copy.
            if (!dir.ForceAlert) return;
            if (trk.State < VanillaAlertness.Alerted) trk.EnterState(VanillaAlertness.Alerted);
        }

        // =============================================================================
        // INTERNALS
        // =============================================================================

        // Closed on the first failure to bind the vanilla reads behind close quarters, and left
        // closed for the session, as BehaviorSystem's capability latches are. Reopened by Clear().
        private static bool _closeQuartersFailed;

        /// <summary>
        /// The close-quarters test for one pair, the caller having already required a clear line:
        /// the pair is Engaged, the player is within <c>cfg.CloseQuartersRange</c> of the
        /// creature's body, and the player is inside vanilla's own sight reach for an alerted
        /// creature.
        ///
        /// THE VANILLA CEILING. An alerted vanilla creature sees a target at distance d only when
        /// d &lt;= m_viewRange * target.GetStealthFactor() (the cone is skipped once alerted, and
        /// the raycast and mist gate are what <c>los</c> already carries). A standing player's
        /// stealth factor settles at 1; a crouched one with maximum Sneak in total darkness bottoms
        /// out at 0.2 before status effects. So the ceiling almost never binds at melee range - but
        /// it is what keeps this rule from ever seeing a player vanilla would not.
        ///
        /// A player not instantiated on this peer has no readable stealth factor, so the rule does
        /// not apply to them - the less-perception answer.
        /// </summary>
        private static bool CloseQuartersSight(CreatureState cs, Player target, in Track trk,
                                               float dist, StealthConfigModel cfg)
        {
            if (trk.State < VanillaAlertness.Engaged) return false;

            // `!(range > 0f)` so a NaN reads as off along with zero and negatives.
            float range = cfg.CloseQuartersRange;
            if (!(range > 0f)) return false;

            if (_closeQuartersFailed) return false;

            // Unity's overloaded ==, so destroyed components are caught as well as null references.
            if (target == null || cs.Ai == null || cs.Creature == null) return false;

            try
            {
                return VanillaCloseQuarters(cs.Ai, cs.Creature, target, dist, range);
            }
            catch (Exception ex)
            {
                _closeQuartersFailed = true;
                ShadowsOfMidgard.Log?.LogError(
                    "[SoM/Perception] Close-quarters sight could not read BaseAI.m_viewRange, " +
                    "Character.GetRadius or Character.GetStealthFactor on this build; for the rest of this " +
                    "session an engaged creature sees you at close range only when the visibility model " +
                    "says so, so in the dark it may stop swinging at a player standing beside it. " +
                    $"Everything else is unaffected. {ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        // Isolated and non-inlined for the reason BehaviorSystem's vanilla wrappers are: a member
        // missing on a future build throws while JITting THIS method, inside the caller's try,
        // instead of while JITting Evaluate and taking every sensing pass down with it.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool VanillaCloseQuarters(BaseAI ai, Character self, Player target,
                                                 float dist, float range)
        {
            // Vanilla dereferences both of these unguarded: GetRadius reads m_collider and
            // GetStealthFactor reads m_nview.
            if (self.GetCollider() == null) return false;
            if (target.m_nview == null || !target.m_nview.IsValid()) return false;

            if (dist - self.GetRadius() > range) return false;

            return dist <= ai.m_viewRange * target.GetStealthFactor();
        }

        /// <summary>Reopens the close-quarters latch. Teardown only.</summary>
        public static void Clear()
        {
            _closeQuartersFailed = false;
        }

        /// <summary>
        /// The "SoM took no measurement this pass" path: nothing sensed, confidence zero, detection
        /// decayed, memory aged. See the call sites for why aging matters more than it looks.
        /// </summary>
        private static void NoMeasurement(ref Track trk, in Directives dir, StealthConfigModel cfg,
                                          float dt, ref PerceptionResult r)
        {
            trk.CanSee = false;
            trk.CanHear = false;
            trk.SensingConfidence = 0f;

            Directives d = dir;
            trk.Detection = SensingMath.Clamp01(trk.Detection - d.DetectionDecay(cfg.DetectionDecay) * dt);
            trk.TimeSinceSeen += dt;

            // The LOS bit is cleared too. Leaving a stale "true" behind would mean the next
            // evaluation of an alerted track could reuse it inside the recheck window, which is the
            // latch this file exists to prevent, arriving by the back door.
            trk.HadLos = false;

            r.Detection = trk.Detection;
        }
    }
}
