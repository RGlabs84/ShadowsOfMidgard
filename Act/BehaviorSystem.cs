using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // THE DECISION -> VANILLA BRIDGE
    // =====================================================================================
    //
    // One StealthDecision in, vanilla AI commands out. Nothing here decides anything: the brain has
    // already run, the rung is already on the Track, and this file's whole job is to translate an
    // intent into the smallest set of vanilla calls that expresses it - and, far more often, into no
    // call at all.
    //
    // -------------------------------------------------------------------------------------
    // THE CENTRAL RESTRAINT, WHICH IS ALSO THE MOST COMMON OUTCOME
    // -------------------------------------------------------------------------------------
    // When the movement directive carries Vector3.zero / Speed 0 / MovementStrategy.None, DO NOTHING.
    // That triple is not "stand still" and it is not unfinished code - it is
    // MovementEvaluator's deliberate signal that VANILLA OWNS MOVEMENT for this state, because
    // vanilla has a real m_targetCreature and will pathfind to it, close to its own weapon range and
    // run its per-creature attack approach. Calling SetMoveDir(zero) there would freeze the creature
    // mid-chase; calling SetMoveDir(toward the player) would stomp the pathfinder with a beeline and
    // walk the creature into the wall it was routing around. MovementEvaluator's file header says
    // this has already been "fixed" once. It is the same restraint v1 shipped
    // (_legacy/Systems/BehaviorSystem.cs:304-310) and it is carried over unchanged.
    //
    // SoM steers in exactly one case vanilla genuinely cannot handle: the creature has LOST the
    // target, so vanilla has no destination, but SoM still remembers where the player was. That is
    // the search, and it goes through vanilla's own pathfinder (MoveTo), not through a beeline.
    //
    // -------------------------------------------------------------------------------------
    // ALL THE REFLECTION IS GONE. THIS IS THE BEST ARGUMENT IN THE CODEBASE FOR THAT.
    // -------------------------------------------------------------------------------------
    // v1 built three cached reflection bindings in a static constructor: a delegate for
    // BaseAI.SetTargetInfo(ZDOID), a delegate for BaseAI.MoveTo(float,Vector3,float,bool), and
    //
    //     AccessTools.FieldRefAccess<BaseAI, Character>("m_targetCreature")
    //
    // The field is declared PRIVATE ON MonsterAI, not on BaseAI (facts §1.5; decompile L5730, inside
    // `public class MonsterAI : BaseAI` at L5620). FieldRefAccess named the wrong declaring type, threw,
    // and the throw landed in a `catch (Exception ex) { LogError(...) }` in a static constructor -
    // so `_targetCreatureRef` stayed null, every `SetTarget` call silently did nothing, and ALLY
    // CALLING WAS INERT FOR THE ENTIRE 1.x LINE. Nobody noticed, because the failure was one log line
    // at startup and a feature that simply never fired.
    //
    // The project compiles against assembly_publicizer.dll, which IS assembly_valheim with every
    // private, protected and internal member made public. `monster.m_targetCreature = target` and
    // `ai.MoveTo(dt, point, dist, true)` are plain C#, checked by the compiler, against the real
    // declaring type. Reflection did not make v1's binding safer - it converted a build error into a
    // silent runtime no-op. Do not reach for AccessTools out of habit; there is nothing here it can
    // do that the compiler cannot do better and earlier.
    //
    // WHAT THE PUBLICIZED BUILD DOES NOT GIVE YOU is a guarantee that the member still exists on a
    // FUTURE game build. That is what VanillaBind's probe is for, and where a member SoM calls has no
    // capability row, the call is isolated in its own [MethodImpl(NoInlining)] wrapper so that a
    // MissingMethodException is thrown while JITting that wrapper - inside this file's try/catch -
    // rather than while JITting the method that contains it. Same reasoning, verbatim, as
    // CreatureRegistry.RosterPrimary/RosterFallback.
    //
    // -------------------------------------------------------------------------------------
    // SetTargetInfo IS DELETED, AND v1's NAME FOR IT WAS A MISNOMER
    // -------------------------------------------------------------------------------------
    // v1's SetAITarget "set the AI target" by calling BaseAI.SetTargetInfo(ZDOID). Its entire body is
    //
    //     protected void SetTargetInfo(ZDOID targetID) {
    //         m_nview.GetZDO().Set(ZDOVars.s_haveTargetHash, !targetID.IsNone());   // L5456-5459
    //     }
    //
    // It stores a BOOL. The ZDOID is used for nothing but its IsNone() test. The flag is the one
    // EnemyHud reads to light its "aware" icon (L38577-38580), and MonsterAI.UpdateTarget writes it
    // itself on every tick (L5933/5937) - so a SoM call is redundant the moment vanilla's next
    // UpdateTarget runs, which is the same frame. v2 does not call it, and one uncatalogued vanilla
    // member goes away with it. (It also dereferences m_nview.GetZDO() with no validity check, so
    // v1's call was an NRE waiting for a mid-handover creature.)
    //
    // -------------------------------------------------------------------------------------
    // WHEN THIS RUNS - A CONTRACT THE CALLER MUST HONOUR
    // -------------------------------------------------------------------------------------
    // Apply() MUST be invoked from a MonsterAI.UpdateAI postfix (or equivalently, immediately after
    // vanilla's own AI tick for that creature), NEVER from an arbitrary MonoBehaviour.Update:
    //
    //   * Character.m_moveDir is written by vanilla during its own UpdateAI. A SetMoveDir from a
    //     different phase is either overwritten before it takes effect or overwrites the path vanilla
    //     just computed, depending on script execution order - i.e. it is a coin flip per frame.
    //   * MoveTo() advances the pathfinder by `dt`. Calling it outside vanilla's AI tick moves the
    //     creature twice in one frame.
    //
    // `dt` is therefore VANILLA'S AI-tick delta (the `dt` parameter of MonsterAI.UpdateAI), NOT the
    // scheduler's per-pair evaluation delta. The two differ by an order of magnitude for a distant
    // creature, and feeding the evaluation delta to the pathfinder would teleport it.
    //
    // ONE DECISION PER CREATURE PER PASS. v2 evaluates a creature once per TRACKED PLAYER, so a
    // creature near players A and B produces two decisions - possibly "give up on A" and "attack B".
    // Apply must be called with ONE of them: the creature's best-evidenced track
    // (TrackTable.TryGetBest). Every branch below is additionally scoped to the player the decision
    // is about, so even a caller that applies the wrong one cannot make a creature drop a target it
    // holds on somebody else - but the alert state is deliberately taken from ALL tracks (see
    // AlertDriver.DesiredAlert), because vanilla's m_alerted is one bool and cannot be per player.
    //
    // -------------------------------------------------------------------------------------
    // WHAT IS DELIBERATELY NOT PORTED FROM v1
    // -------------------------------------------------------------------------------------
    // ExecuteCombat / SetCombatStance / GetCombatCooldown. All three of SetCombatStance's branches
    // were empty (`// Note: m_blockChance may not exist in assembly, so we skip it`), so
    // ExecuteCombat's only observable effect was a debug line, and GetCombatCooldown had no caller
    // anywhere in v1. The combat directive is consumed by the attack patch, which is where attack
    // gating belongs; reproducing three empty branches here would be a stub with a docstring.
    // CombatEvaluator's own header already records that the aggression level is a tactic, not a rate.
    //
    // THREADING. Main thread only. ALLOCATION. None on any path except the one-shot error reporter.
    // =====================================================================================

    /// <summary>
    /// Applies a <see cref="StealthDecision"/> to vanilla's AI: alert state, target acquisition and
    /// release, search movement, and the ally-call handoff. The only place in SoM that writes
    /// <c>MonsterAI.m_targetCreature</c> or calls <c>BaseAI.MoveTo</c>.
    /// </summary>
    public static class BehaviorSystem
    {
        // =============================================================================
        // v1 CONSTANTS - carried over, because they are behaviour
        // =============================================================================

        /// <summary>
        /// How close counts as "arrived" at a searched position, in metres. v1's
        /// <c>SEARCH_ARRIVAL_DISTANCE</c>, at v1's value and under v1's name so the two versions
        /// grep alike. Passed straight through as <c>MoveTo</c>'s <c>dist</c> argument, where
        /// vanilla compares it on the XZ plane only (L4790) - so a creature searching a point on a
        /// roof above it counts as arrived, which is vanilla's rule for every other MoveTo call site
        /// and is left alone here.
        /// </summary>
        public const float SEARCH_ARRIVAL_DISTANCE = 1.5f;

        // Below this a direction vector carries no usable heading, and it is also what a
        // `.normalized` of a degenerate vector degrades to. Matches MovementEvaluator's own epsilon
        // so the producer and the consumer agree about what "no direction" means.
        private const float DirectionEpsilon = 1e-4f;

        // =============================================================================
        // CAPABILITY LATCHES for members with no VanillaBind row
        // =============================================================================
        //
        // MonsterAI.SetTarget(Character) and BaseAI.MoveTo(float,Vector3,float,bool) are both called
        // here and neither has a capability row (VanillaBind's table is deliberately short - a row is
        // a maintenance liability). So each gets a one-shot latch instead: the first failure is
        // reported at error level with its consequence, the latch closes, and the feature degrades
        // for the rest of the session rather than throwing once per creature per frame.

        private static bool _setTargetFailed;
        private static bool _moveToFailed;
        private static bool _fleeFailed;
        private static bool _targetReadFailed;
        private static bool _targetWriteFailed;

        private static int _targetsGiven;
        private static int _targetsReleased;
        private static int _pathedMoves;

        // =============================================================================
        // ENTRY POINT
        // =============================================================================

        /// <summary>
        /// Applies one decision to one creature. Returns true when the decision was applied at all;
        /// false means SoM held no opinion about this creature this tick and vanilla is untouched.
        ///
        /// <paramref name="p"/> is the player the decision is about - every target branch is scoped
        /// to that player, so SoM can never drop or steal a target it did not reason about.
        /// <paramref name="dt"/> is VANILLA'S AI-tick delta; see the file header for why that matters
        /// and where this must be called from.
        ///
        /// Never throws: it is reached from inside vanilla's AI tick, where an escaping exception is
        /// unrecoverable and is not rate-limited.
        /// </summary>
        public static bool Apply(CreatureState cs, in PlayerProfile p, StealthDecision decision,
                                 float dt, float now)
        {
            // The one global switch. With SoM inert the game must be byte-for-byte vanilla.
            if (!Runtime.Perceiving) return false;

            // Not retired, owned by this peer, not exempt, tracks rented, components alive, view
            // valid - the single question CreatureState exists to answer.
            if (cs == null || !cs.Drivable) return false;

            if (decision == null) return false;

            // Runtime.Guard takes an Action and would allocate a closure to capture five arguments,
            // on a path that runs once per owned creature per AI tick. Hand-written try/catch with a
            // throttled reporter, exactly as StealthBrain, Perception and CreatureRegistry each do.
            try
            {
                Character self = cs.Creature;
                BaseAI ai = cs.Ai;

                // Unity's overloaded == on both: cs.Drivable already implies Alive, but these are the
                // objects about to be driven.
                if (self == null || ai == null) return false;
                if (self.IsDead()) return false;

                // SLEEPING. Vanilla's MonsterAI.UpdateAI returns at L5964 when asleep and its
                // FindEnemy skips sleeping creatures as targets (L5206). v1's UpdateAI postfix had NO
                // IsSleeping guard (survey §1.7) and could re-drive a sleeping creature from a cached
                // decision up to 60 frames old. Driving a creature vanilla considers asleep is more
                // perception than vanilla grants, and it is also visibly wrong - a sleeping draugr
                // walking to a search point. StealthBrain bails on the same condition, so a sleeping
                // creature normally has nothing to apply; this is the second half of that guard, in
                // the layer that would do the moving.
                if (ai.IsSleeping()) return false;

                // ALERT FIRST, AND FROM ALL TRACKS. Vanilla's m_alerted is one bool per creature and
                // cannot be per player, so the driver reads the highest rung across every track
                // rather than this decision's rung - see AlertDriver.DesiredAlert. Driving it from
                // whichever decision the scheduler happened to apply last would make a creature's
                // alert state depend on iteration order.
                AlertDriver.DriveFromTracks(cs, now);

                ExecuteAction(cs, in p, decision, dt, now);

                // THE ALLY CALL IS AN ENQUEUE, NOT A CALL. GroupEvaluator already decided WHETHER to
                // call, using the per-creature absolute deadline on CreatureState.Group; this is not
                // re-decided here (that would be two clocks for one behaviour). AllyCall owns the
                // amortisation and the roster scan. Read off GroupBehavior rather than off
                // RecommendedAction because DetermineAction never emits AIBehaviorAction.CallForHelp -
                // the intent travels on the group packet, and a creature can be Attacking AND calling.
                if (decision.GroupBehavior.CallForHelp)
                {
                    AllyCall.Request(cs, p != null ? p.PlayerId : 0L,
                                     decision.GroupBehavior.AlertRadius, now);
                }

                // Self-gating and transition-keyed inside the debugger, so this costs one bool test
                // with debug off. Takes the three values rather than a formatted string - the string
                // BUILDING is the cost this debugger exists to avoid.
                StealthDebugger.LogUpdateAI(self, decision.State, decision.DetectionLevel,
                                            decision.RecommendedAction);

                return true;
            }
            catch (Exception ex)
            {
                ReportOnce("BehaviorSystem.Apply", ex);
                return false;
            }
        }

        // =============================================================================
        // ACTION DISPATCH - v1's ExecuteAction, ladder for ladder
        // =============================================================================

        /// <summary>
        /// v1 <c>BehaviorSystem.ExecuteAction</c>, branch for branch, with the target operations
        /// scoped to <paramref name="p"/> and the reflection removed.
        ///
        /// Split out of <see cref="Apply"/> and public so the patch layer can drive one aspect
        /// without the others while testing, and so the branch table is readable on its own. It
        /// repeats <see cref="Apply"/>'s guards rather than trusting them: a public entry point that
        /// assumes its caller checked something is a public entry point that will one day be called
        /// by something that did not.
        ///
        /// <paramref name="now"/> is unused by the branch table as it stands. It is in the signature
        /// because every act-layer entry point takes the frame's <c>Time.time</c>, so no caller has
        /// to work out which of them need it, and because the two things most likely to be added
        /// here - a per-action debounce and a timestamp on a target handoff - both would. Passing a
        /// float nothing reads costs a register; making callers remember which overload wants a
        /// clock costs a bug.
        /// </summary>
        public static void ExecuteAction(CreatureState cs, in PlayerProfile p, StealthDecision decision,
                                         float dt, float now)
        {
            if (!Runtime.Perceiving) return;
            if (cs == null || !cs.Drivable) return;
            if (decision == null) return;

            // The player this decision is about, as a Character, or null when they are not
            // instantiated on this peer. Null is normal, not an error: PlayerRegistry tracks remote
            // players by their long id and ZDO-backed pose, and a creature this peer owns can be near
            // a player whose Player object lives on another client. Every branch below degrades
            // sensibly on null - see each one.
            Character targetChar = (p != null) ? p.Player : null;

            switch (decision.RecommendedAction)
            {
                case AIBehaviorAction.Idle:
                    // SoM has given up on this player, or never had them. Drop the vanilla target IF
                    // it is this player - see ReleaseTarget for why the scoping is not optional.
                    ReleaseTarget(cs, targetChar);
                    break;

                case AIBehaviorAction.Flee:
                case AIBehaviorAction.StrategicRetreat:
                    // v1: "Don't attack while fleeing". Same order - release, then steer.
                    ReleaseTarget(cs, targetChar);

                    // v1 gated the movement on `target != null`. Kept: the flee geometry is derived
                    // from the player's position, so with no player there is nothing it can mean.
                    //
                    // ROUTED THROUGH VANILLA'S OWN FLEE, NOT ApplyMovement. The raw
                    // SetMoveDir(away) this branch used to make shipped THE MOONWALK: a monster's
                    // body rotates toward m_lookYaw and nothing else (Character.AlwaysRotateCamera
                    // returns true for every non-player, decompile L9719, so UpdateRotation's
                    // LookRotation(m_moveDir) branch at L8451 is dead code for them), and a bare
                    // m_moveDir write never touches the look yaw - so the creature kept FACING the
                    // player while world velocity dragged it away, forward_speed went negative,
                    // and the animator played the backpedal blend at full magnitude. FleeFrom
                    // calls BaseAI.Flee, which picks a path-validated flee point and funnels it
                    // through MoveTowards - LookTowards, the turn-in-place throttle and SetRun,
                    // exactly what a vanilla creature does when it runs away.
                    if (targetChar != null) FleeFrom(cs, targetChar.transform.position, dt);
                    break;

                case AIBehaviorAction.Pursue:
                case AIBehaviorAction.Attack:
                    // Acquire, then get out of the way. SoM does NOT drive movement here: vanilla has
                    // a real target now and owns the pathfinding, the spacing and the attack
                    // approach. MovementEvaluator emits the no-opinion triple for exactly these two
                    // rungs, so ApplyMovement would return immediately anyway - not calling it at all
                    // is the same behaviour stated once instead of twice.
                    //
                    // A dead player is not a target. Vanilla's own SetTarget does not test IsDead, but
                    // it is reached from OnDamaged where the attacker is definitionally alive; SoM
                    // reaches it from a stealth model that keeps a track for several seconds after
                    // the player stops existing.
                    if (targetChar != null && !targetChar.IsDead()) TryGiveTarget(cs, targetChar);
                    break;

                case AIBehaviorAction.Search:
                case AIBehaviorAction.Investigate:
                    // THE ONE CASE VANILLA CANNOT DO ITSELF. The creature has lost the target, so
                    // vanilla has no m_targetCreature and therefore no destination; SoM still
                    // remembers where the player was. Routed through vanilla's own pathfinder so the
                    // creature goes around obstacles instead of walking into them.
                    //
                    // Gated on HasValue and not on `!= Vector3.zero`: null and world origin are
                    // different answers, and StealthDecision.SearchTarget is a Nullable precisely so
                    // that a never-sensed track cannot be mistaken for a search target at (0,0,0).
                    // MovementEvaluator only fills it behind Track.HasEverSeen.
                    if (decision.SearchTarget.HasValue)
                        MoveToPathed(cs, decision.SearchTarget.Value, SEARCH_ARRIVAL_DISTANCE, dt);
                    break;

                default:
                    // Patrol is vanilla's own behaviour and SoM has nothing to add to it.
                    // CallForHelp is unreachable as a PRIMARY action - StealthBrain.DetermineAction's
                    // ladder never emits it (v1's identical ladder did not either, which made v1's
                    // `case CallForHelp:` dead code). The call-for-help intent travels on
                    // decision.GroupBehavior and is enqueued by Apply.
                    break;
            }
        }

        // =============================================================================
        // MOVEMENT
        // =============================================================================

        /// <summary>
        /// Moves toward <paramref name="point"/> using vanilla's pathfinder. Returns true when
        /// vanilla reports the destination reached.
        ///
        /// <c>BaseAI.MoveTo(float dt, Vector3 point, float dist, bool run)</c> (L4774) runs FindPath
        /// and follows the waypoints, which is what makes a searching creature route around a wall
        /// instead of pressing into it. It is <c>protected</c> in the shipped assembly and public in
        /// the publicized one - a direct call, not a delegate.
        ///
        /// <c>run: true</c> IS DELIBERATE AND IT IS WHERE THE SEARCH-PACE HAZARD LIVES. The creature
        /// is put on m_runSpeed - its chase speed - and this method NEVER multiplies by
        /// <c>MovementDirective.Speed</c>. MovementEvaluator's remarks spell out why: v1's two
        /// consumers were disjoint by construction, because the search path went through MoveToPathed
        /// (which ignores Speed) while the only consumer that multiplied by Speed was the FLEE branch,
        /// which is never Search/Investigate. cfg.SearchSpeedFactor was applied in ONE place - the
        /// Character.SetMoveDir prefix. KEEP THAT DISJOINTNESS: if the patch layer ports that prefix,
        /// it must stay gated on the search actions only, and nothing may also multiply Speed here,
        /// or a non-default configuration compounds to factor-squared - invisible at the default,
        /// because 0.5 is also what v1 hardcoded.
        /// </summary>
        public static bool MoveToPathed(CreatureState cs, Vector3 point, float stopDistance, float dt)
        {
            if (cs == null || !cs.Drivable) return false;

            BaseAI ai = cs.Ai;
            if (ai == null) return false;

            // A NaN destination poisons FindPath and every downstream comparison silently, because
            // every comparison against NaN is false. Cheap to refuse here; undiagnosable later.
            if (float.IsNaN(point.x) || float.IsNaN(point.y) || float.IsNaN(point.z)) return false;

            // A negative or non-finite dt runs the pathfinder backwards. Vanilla's own callers pass
            // the AI-tick delta, which is always sane; SoM's caller might not be.
            if (float.IsNaN(dt) || dt < 0f) dt = 0f;

            // MoveTo compares `dist` against a distance, and every comparison against NaN is false -
            // so a NaN arrival radius means the creature never arrives and keeps re-pathing forever.
            if (float.IsNaN(stopDistance) || stopDistance < 0f) stopDistance = 0f;

            if (!_moveToFailed)
            {
                try
                {
                    bool arrived = VanillaMoveTo(ai, dt, point, stopDistance, true);
                    _pathedMoves++;
                    return arrived;
                }
                catch (Exception ex)
                {
                    // The member is gone or its shape changed. Latch, say so once with the
                    // consequence, and fall through to the degraded rung for the rest of the session.
                    _moveToFailed = true;
                    ShadowsOfMidgard.Log?.LogError(
                        "[SoM/BehaviorSystem] BaseAI.MoveTo(float,Vector3,float,bool) could not be called; " +
                        "searching creatures fall back to straight-line movement for the rest of this session, " +
                        "so they will walk into walls they would otherwise have routed around. Everything else " +
                        $"is unaffected. {ex.GetType().Name}: {ex.Message}");
                }
            }

            // DEGRADED RUNG - v1's fallback, kept. A straight line is worse than a path but it is not
            // wrong: the creature still heads for the remembered coordinate, and vanilla's own
            // collision handling stops it at obstacles. Returns false because there is no arrival
            // test on this rung; the caller re-issues next tick, which is what it does anyway.
            Vector3 toPoint = point - cs.Tf.position;
            float len = toPoint.magnitude;
            if (len <= DirectionEpsilon) return true;    // standing on it: arrived, for this rung

            MovementDirective fallback;
            fallback.Direction = toPoint / len;
            fallback.Speed = 1f;
            fallback.ShouldRun = true;
            fallback.Strategy = MovementStrategy.TowardLastSeen;
            ApplyMovement(cs, in fallback);
            return false;
        }

        /// <summary>
        /// Runs this creature away from <paramref name="threatPos"/> using vanilla's own flee
        /// behaviour - <c>BaseAI.Flee(float dt, Vector3 from)</c> (L4361), protected in the shipped
        /// assembly and public in the publicized one.
        ///
        /// WHY VANILLA'S FLEE AND NOT A DIRECTION WRITE. Flee picks a REACHABLE point (up to ten
        /// candidate bearings tested with HavePath, water and lava avoided), re-picks it only every
        /// <c>m_fleeInterval</c> (2 s), and walks it through MoveTo -> MoveTowards - which is where
        /// LookTowards, the turn-in-place throttle (moveDir = transform.forward scaled by
        /// alignment, L4679-4686) and SetRun live. Every one of those is an invariant the old raw
        /// SetMoveDir path silently deleted, and the missing LookTowards was the moonwalk: see the
        /// flee branch in <see cref="ExecuteAction"/>.
        ///
        /// THE RUN GAIT COMES FROM ALERTNESS, AS VANILLA HAS IT: Flee's own MoveTo call passes
        /// <c>run: IsAlerted()</c>, and AlertDriver has already driven m_alerted true for any
        /// creature SoM orders to retreat (flee requires Alerted+). The FLEE PACE is then scaled
        /// down by the Character.SetMoveDir prefix reading cfg.FleeSpeedFactor - one factor, one
        /// place, same disjointness rule as SearchSpeedFactor (see <see cref="MoveToPathed"/>'s
        /// remarks).
        ///
        /// Same phase contract as MoveToPathed: vanilla's AI tick only, vanilla's own dt.
        /// </summary>
        public static void FleeFrom(CreatureState cs, Vector3 threatPos, float dt)
        {
            if (cs == null || !cs.Drivable) return;

            BaseAI ai = cs.Ai;
            if (ai == null) return;

            // Same refusals as MoveToPathed, for the same reasons: NaN poisons FindPath and every
            // comparison downstream silently, and a negative dt runs the flee timer backwards.
            if (float.IsNaN(threatPos.x) || float.IsNaN(threatPos.y) || float.IsNaN(threatPos.z)) return;
            if (float.IsNaN(dt) || dt < 0f) dt = 0f;

            if (!_fleeFailed)
            {
                try
                {
                    VanillaFlee(ai, dt, threatPos);
                    return;
                }
                catch (Exception ex)
                {
                    // The member is gone or its shape changed. Latch, say so once with the
                    // consequence, degrade for the rest of the session.
                    _fleeFailed = true;
                    ShadowsOfMidgard.Log?.LogError(
                        "[SoM/BehaviorSystem] BaseAI.Flee(float,Vector3) could not be called; fleeing creatures " +
                        "fall back to straight-line retreat for the rest of this session, so they may back into " +
                        "obstacles they would otherwise have routed around. Everything else is unaffected. " +
                        $"{ex.GetType().Name}: {ex.Message}");
                }
            }

            // DEGRADED RUNG. A straight line away is worse than a pathed flee but it is not wrong,
            // and ApplyMovement now keeps facing and gait consistent with travel on its own.
            Vector3 away = cs.Tf.position - threatPos;
            away.y = 0f;
            float len = away.magnitude;
            if (len <= DirectionEpsilon) return;   // threat is on top of us: nowhere to run

            MovementDirective fallback;
            fallback.Direction = away / len;
            fallback.Speed = 1f;
            fallback.ShouldRun = true;
            fallback.Strategy = MovementStrategy.AwayFromPlayer;
            ApplyMovement(cs, in fallback);
        }

        /// <summary>
        /// Applies a movement directive by writing <c>Character.m_moveDir</c>, the look direction
        /// and the run flag - the same three writes vanilla's <c>MoveTowards</c> makes, in the
        /// same shape, so facing, gait and travel can never disagree.
        ///
        /// THE FIRST BRANCH IS THE POINT OF THE METHOD - see the file header. A zero direction, a
        /// zero speed or <see cref="MovementStrategy.None"/> all mean "SoM has no opinion, leave
        /// vanilla's movement alone", and all three are tested rather than just the one v1 tested, so
        /// that a future evaluator edit cannot express the intent half way and have it applied.
        /// </summary>
        public static void ApplyMovement(CreatureState cs, in MovementDirective movement)
        {
            if (cs == null || !cs.Drivable) return;

            // v1's exact test first, so the ported behaviour is visibly the same one. Vector3's ==
            // is an epsilon compare on the difference, not a bitwise one, so a direction that
            // degenerated during normalisation reads as zero here too.
            if (movement.Direction == Vector3.zero) return;
            if (movement.Strategy == MovementStrategy.None) return;
            if (movement.Speed <= 0f) return;

            // A NaN component reaches m_moveDir and from there the physics step. `.normalized` of a
            // near-zero vector is the usual source; MovementEvaluator guards its own divisions, but
            // this is the last gate before the value leaves SoM.
            Vector3 dir = movement.Direction;
            if (float.IsNaN(dir.x) || float.IsNaN(dir.y) || float.IsNaN(dir.z)) return;

            Character c = cs.Creature;
            if (c == null || c.IsDead()) return;

            // FACING FOLLOWS TRAVEL, AND IT MUST BE WRITTEN EXPLICITLY. A monster's body rotates
            // toward m_lookYaw and nothing else: Character.AlwaysRotateCamera() returns true for
            // every non-player (decompile L9719), which forces UpdateRotation (L8451) onto the
            // m_lookYaw branch permanently - the LookRotation(m_moveDir) alternative is dead code
            // for them. v1 and 2.1.0 both omitted this write, so a creature steered here kept
            // facing wherever vanilla last pointed it while m_moveDir dragged it elsewhere;
            // forward_speed (world velocity dotted onto the body's forward, L8298) went negative
            // and the animator played the backpedal blend - the moonwalk. SetLookDir normalises
            // and refreshes m_lookYaw; vanilla's own MoveTowards does exactly this via LookTowards
            // before every SetMoveDir (L4678).
            c.SetLookDir(dir);

            // THE TURN-IN-PLACE THROTTLE, vanilla's own arithmetic (MoveTowards' smooth branch,
            // L4679-4686): movement happens along the body's CURRENT forward, scaled by how far
            // the body still has to rotate - zero throttle at m_moveMinAngle (10 degrees default)
            // or more of misalignment, full throttle once aligned. Without it the creature slides
            // sideways during the half-second the turn takes; with it, it turns first and then
            // runs, which is the gait every vanilla creature shows. The y component rides through
            // untouched, as vanilla passes it.
            Vector3 flat = dir;
            flat.y = 0f;
            float minAngle = cs.Ai != null ? cs.Ai.m_moveMinAngle : 10f;
            float throttle = 1f;
            if (minAngle > 0f && flat.sqrMagnitude > DirectionEpsilon * DirectionEpsilon)
            {
                throttle = 1f - Mathf.Clamp01(Vector3.Angle(flat, c.transform.forward) / minAngle);
            }

            // Character.UpdateWalking multiplies m_moveDir by the gait speed and, for non-players,
            // never renormalises it (the renormalise at L8196 is IsPlayer()-gated) - so scaling
            // the magnitude scales the actual velocity. That is why Speed is applied here as a
            // magnitude rather than as a separate speed field.
            Vector3 moveDir = c.transform.forward * (throttle * movement.Speed);
            moveDir.y = dir.y * movement.Speed;
            c.SetMoveDir(moveDir);

            // SetRun writes m_run, WHICH IS THE ONLY INPUT THE GAIT READS. The m_running field the
            // previous version assigned is private derived state: UpdateMotion zeroes it every
            // physics frame (L7950) and UpdateWalking recomputes it from CheckRun(m_run, ...) at
            // L8187 before anything consumes it - so the old write was a per-frame no-op and a
            // "sprinting" flee actually jogged. CheckRun re-deciding the gait from m_run and the
            // magnitude is not a hazard to route around; it is the mechanism.
            c.SetRun(movement.ShouldRun);

            // Logs on strategy CHANGE - the direction vector churns every frame and a per-frame line
            // is what produced v1's 65k-line sessions.
            StealthDebugger.LogMovement(cs.Ai, movement.Strategy, moveDir, movement.Speed, movement.ShouldRun);
        }

        // =============================================================================
        // TARGET READ / WRITE
        // =============================================================================

        /// <summary>
        /// Reads the creature's current vanilla target. Returns FALSE when the target could not be
        /// read at all, and TRUE with a possibly-null <paramref name="target"/> when it could.
        ///
        /// THE TWO OUTCOMES ARE NOT THE SAME AND CALLERS MUST NOT COLLAPSE THEM. "vanilla holds no
        /// target" and "SoM cannot tell what vanilla holds" lead to opposite decisions in
        /// <see cref="AlertDriver"/>: the first permits a de-alert, the second must not. This is the
        /// single reader of <c>MonsterAI.GetTargetCreature()</c> in the act layer, so the two files
        /// cannot come to disagree about what null means.
        /// </summary>
        public static bool TryGetTarget(CreatureState cs, out Character target)
        {
            target = null;
            if (cs == null) return false;
            return TryGetTarget(cs.Monster, out target);
        }

        /// <summary>
        /// The <see cref="MonsterAI"/> spelling, for callers holding a creature with no
        /// <see cref="CreatureState"/>. Same contract as the <see cref="CreatureState"/> overload:
        /// false means "unreadable", true with a null target means "vanilla holds none".
        /// </summary>
        public static bool TryGetTarget(MonsterAI monster, out Character target)
        {
            target = null;

            if (monster == null) return false;

            // The capability gate, but only once the probe has run. Before that, use the member this
            // assembly was compiled against: it is correct by construction on the build SoM was
            // compiled for, and VanillaBind gets the last word as soon as it runs. Same ladder as
            // CreatureRegistry.ResolveRosterRung.
            if (VanillaBind.Probed && !VanillaBind.TargetReadAvailable) return false;
            if (_targetReadFailed) return false;

            try
            {
                target = ReadTarget(monster);
                return true;
            }
            catch (Exception ex)
            {
                _targetReadFailed = true;
                ShadowsOfMidgard.Log?.LogError(
                    "[SoM/BehaviorSystem] MonsterAI.GetTargetCreature() could not be called; SoM can no longer " +
                    "tell what a creature is fighting. Consequence: SoM will not de-alert any creature for the " +
                    "rest of this session (it cannot prove vanilla does not want it alerted), and will neither " +
                    "hand out nor release a target. Every one of those is the conservative direction. " +
                    $"{ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Hands this creature a target, using vanilla's own acquisition semantics. Returns true when
        /// the target was actually assigned.
        ///
        /// IT WILL NOT STEAL AN EXISTING TARGET, AND THAT IS VANILLA'S RULE, NOT A SoM POLICY.
        /// <c>MonsterAI.SetTarget(Character)</c> (L5808) is:
        ///
        ///     if (attacker != null &amp;&amp; m_targetCreature == null &amp;&amp;
        ///         (!attacker.IsPlayer() || !m_character.IsTamed()))
        ///     { m_targetCreature = attacker; m_lastKnownTargetPos = attacker.transform.position;
        ///       m_beenAtLastPos = false; m_targetStatic = null; }
        ///
        /// Calling vanilla's own method rather than writing the field gets four things right that a
        /// bare field write gets wrong: the don't-steal rule, the last-known position (without which
        /// MonsterAI.UpdateAI paths to wherever the PREVIOUS target was - L6141, L6180), the
        /// been-at-last-pos reset, and clearing a static target the creature was chewing on.
        ///
        /// NOT STEALING IS ALSO WHY THIS CANNOT PERCEIVE MORE THAN VANILLA (rule 8). SoM only ever
        /// fills a target slot vanilla left empty, and vanilla's own FindEnemy would have filled it
        /// with the same player within 2 s anyway - because it is SoM's sense prefixes that answer
        /// FindEnemy's CanSenseTarget call. This is a latency improvement on vanilla's acquisition,
        /// not an extra one.
        /// </summary>
        public static bool TryGiveTarget(CreatureState cs, Character target)
        {
            if (cs == null || !cs.Drivable) return false;
            return TryGiveTarget(cs.Monster, target);
        }

        /// <summary>
        /// The <see cref="MonsterAI"/> spelling, for <see cref="AllyCall"/>, which reaches recipients
        /// that may have no <see cref="CreatureState"/>. Applies the ownership test itself.
        /// </summary>
        public static bool TryGiveTarget(MonsterAI monster, Character target)
        {
            if (monster == null) return false;
            if (target == null || target.IsDead()) return false;

            if (VanillaBind.Probed && !VanillaBind.TargetWriteAvailable) return false;

            // m_targetCreature is LOCAL state. On a creature this peer does not own, the owning peer
            // runs the AI and overwrites it on its next UpdateTarget, so the write is at best a
            // one-frame no-op and at worst two brains on one body. The ally path degrades to
            // raising alert only, which is a real effect: the owner's own FindEnemy then acquires
            // normally, through SoM's sense prefixes on that peer.
            if (!CreatureRegistry.IsAuthoritative(monster)) return false;

            // A tamed creature keeps pure vanilla behaviour end to end; vanilla's own SetTarget
            // refuses a player target for a tamed creature anyway (the `!m_character.IsTamed()`
            // clause), and SoM should not be handing one anything.
            Character self = monster.m_character;
            if (self == null || self.IsDead()) return false;
            if (self.m_nview != null && self.IsTamed()) return false;

            // Do not hand a creature itself. Both operands are already proven live by the tests
            // above, so Unity's overloaded == is a plain identity compare here.
            if (self == target) return false;

            // THE DON'T-STEAL RULE, ASKED EXPLICITLY RATHER THAN LEFT TO VANILLA'S SILENT REFUSAL.
            // MonsterAI.SetTarget already tests `m_targetCreature == null` and does nothing when it
            // fails - so calling it blind would work, but SoM would count and log a handoff that did
            // not happen, and "why does the log say the ally was retargeted when it clearly was not"
            // is exactly the kind of question that costs an afternoon. Asking first also makes the
            // common case - a creature that is already fighting - one field read instead of a call.
            //
            // AN UNREADABLE TARGET REFUSES THE WRITE. SoM does not assert a target assignment it
            // cannot verify: the alternative is claiming to have redirected a creature that may
            // already be chasing somebody else. The degradation is the documented, safe one - the
            // ally is still alerted, and vanilla's own FindEnemy acquires normally from there.
            Character existing;
            if (!TryGetTarget(monster, out existing)) return false;
            if (existing != null) return false;

            if (!_setTargetFailed)
            {
                try
                {
                    VanillaSetTarget(monster, target);
                    _targetsGiven++;
                    StealthDebugger.LogTargetChange(monster, target.GetZDOID());
                    return true;
                }
                catch (Exception ex)
                {
                    _setTargetFailed = true;
                    ShadowsOfMidgard.Log?.LogError(
                        "[SoM/BehaviorSystem] MonsterAI.SetTarget(Character) could not be called; falling back to " +
                        "assigning m_targetCreature directly for the rest of this session. The fallback does NOT set " +
                        "m_lastKnownTargetPos, so a creature that acquires a target this way may briefly path toward " +
                        $"its previous target's last position before its own UpdateTarget corrects it. {ex.GetType().Name}: {ex.Message}");
                }
            }

            return GiveTargetFallback(monster, target);
        }

        // The degraded rung. Writes only the field that HAS a capability row (m_targetCreature) and
        // deliberately does not touch m_lastKnownTargetPos / m_beenAtLastPos / m_targetStatic: if
        // SetTarget's shape changed enough to throw, the private fields its body wrote are exactly
        // the ones least likely to still be there, and a MissingFieldException here would take the
        // fallback down with the primary. The don't-steal test has already been made by the caller.
        private static bool GiveTargetFallback(MonsterAI monster, Character target)
        {
            if (_targetWriteFailed) return false;

            try
            {
                WriteTarget(monster, target);
                _targetsGiven++;
                StealthDebugger.LogTargetChange(monster, target.GetZDOID());
                return true;
            }
            catch (Exception ex)
            {
                _targetWriteFailed = true;
                ShadowsOfMidgard.Log?.LogError(
                    "[SoM/BehaviorSystem] MonsterAI.m_targetCreature is not writable on this build; SoM can no " +
                    "longer hand a target to a creature. Ally calling degrades to raising alert only, which is " +
                    "still a real effect - vanilla's own FindEnemy then acquires normally. Nothing else changes. " +
                    $"{ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Clears the creature's vanilla target, but ONLY when that target is
        /// <paramref name="onlyIfHolding"/>. Returns true when a target was actually released.
        ///
        /// THE SCOPING IS THE WHOLE METHOD. v2 evaluates a creature once per tracked player, so
        /// "I have given up on player A" arrives as a decision that must not touch a target the
        /// creature holds on player B, on a neighbouring creature, or on a structure. v1 could not
        /// have this bug - it only ever evaluated against Player.m_localPlayer - and its ResetAI
        /// cleared unconditionally. Porting that shape into v2 would give one player's give-up the
        /// power to call off another player's chase.
        ///
        /// It also keeps v1's anti-spam guard: nothing is written when there is nothing to clear.
        /// v1 added that guard after unconditional re-assertion produced 61k "SetAITarget -> 0:0" log
        /// lines and fought vanilla's own target handling every frame.
        ///
        /// WHY RELEASING AT ALL, WHEN VANILLA GIVES UP BY ITSELF. Vanilla's own give-up block clears
        /// the target at m_timeSinceSensedTargetCreature > 30 s (L5940-5949). SoM's give-up horizon
        /// is <c>cfg.GiveUpTime</c>, 8 s by default - and the whole acceptance criterion "A alerts a
        /// greydwarf, retreats indoors and shuts the door: the greydwarf loses him" is about that
        /// shorter horizon being observable. Without this, the creature keeps pathing to
        /// m_lastKnownTargetPos for another twenty seconds. m_targetStatic is deliberately NOT
        /// cleared: a creature chewing on a door has nothing to do with player stealth.
        /// </summary>
        public static bool ReleaseTarget(CreatureState cs, Character onlyIfHolding)
        {
            if (cs == null || !cs.Drivable) return false;

            // SoM does not clear a target it cannot name. A null here means the player this decision
            // is about is not instantiated on this peer, so there is no way to prove the creature is
            // chasing THEM rather than somebody else.
            if (onlyIfHolding == null) return false;

            MonsterAI monster = cs.Monster;
            if (monster == null) return false;

            Character current;
            if (!TryGetTarget(cs, out current)) return false;   // unreadable: no opinion
            if (current == null) return false;                  // nothing to clear (v1's anti-spam guard)

            // Unity's overloaded == compares identity for two live objects and also catches the case
            // where one of them has been destroyed since the decision was made.
            if (current != onlyIfHolding) return false;         // vanilla is chasing somebody else

            if (VanillaBind.Probed && !VanillaBind.TargetWriteAvailable) return false;
            if (_targetWriteFailed) return false;

            try
            {
                WriteTarget(monster, null);
                _targetsReleased++;
                StealthDebugger.LogTargetChange(monster, ZDOID.None);
                return true;
            }
            catch (Exception ex)
            {
                _targetWriteFailed = true;
                ShadowsOfMidgard.Log?.LogError(
                    "[SoM/BehaviorSystem] MonsterAI.m_targetCreature is not writable on this build; SoM can no " +
                    "longer release a target when its own give-up horizon expires. Creatures fall back to " +
                    "vanilla's 30 s give-up, which is longer - less responsive, never more perceptive. " +
                    $"{ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        // =============================================================================
        // ISOLATED VANILLA CALLS
        // =============================================================================
        //
        // EACH OF THESE LIVES IN ITS OWN NON-INLINED METHOD ON PURPOSE. The JIT resolves every member
        // token in a method body when it compiles that body, so a build on which one of these members
        // has been renamed would throw MissingMethodException / MissingFieldException while compiling
        // the method that CONTAINS the call - taking the whole surrounding method down before its
        // try/catch could ever run. Isolated and non-inlined, the JIT failure happens on first
        // invocation, inside the caller's try, where the latch and the log line can see it. Identical
        // reasoning to CreatureRegistry.RosterPrimary/RosterFallback.

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool VanillaMoveTo(BaseAI ai, float dt, Vector3 point, float dist, bool run)
            => ai.MoveTo(dt, point, dist, run);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool VanillaFlee(BaseAI ai, float dt, Vector3 from)
            => ai.Flee(dt, from);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void VanillaSetTarget(MonsterAI monster, Character target)
            => monster.SetTarget(target);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Character ReadTarget(MonsterAI monster) => monster.GetTargetCreature();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WriteTarget(MonsterAI monster, Character target)
            => monster.m_targetCreature = target;

        // =============================================================================
        // DIAGNOSTICS AND TEARDOWN
        // =============================================================================

        /// <summary>Drops the session counters and re-opens the capability latches. Teardown and
        /// world unload only - a reload deserves fresh failures rather than yesterday's.</summary>
        public static void Clear()
        {
            _setTargetFailed = false;
            _moveToFailed = false;
            _fleeFailed = false;
            _targetReadFailed = false;
            _targetWriteFailed = false;

            _targetsGiven = 0;
            _targetsReleased = 0;
            _pathedMoves = 0;
        }

        /// <summary>One line describing what the bridge has done. Allocates - diagnostics only.</summary>
        public static string DebugSummary()
        {
            return $"[SoM/BehaviorSystem] targetsGiven={_targetsGiven} targetsReleased={_targetsReleased} " +
                   $"pathedMoves={_pathedMoves} latches[setTarget={_setTargetFailed} moveTo={_moveToFailed} " +
                   $"flee={_fleeFailed} targetRead={_targetReadFailed} targetWrite={_targetWriteFailed}]";
        }

        // =============================================================================
        // ERROR REPORTING
        // =============================================================================

        // One line per site, then silence. This is reached from inside vanilla's AI tick, per owned
        // creature; unthrottled, a body that throws would produce tens of thousands of lines a minute
        // and bury the stack trace worth reading.
        private static readonly HashSet<string> _reported = new HashSet<string>();

        private static void ReportOnce(string site, Exception ex)
        {
            if (!_reported.Add(site)) return;

            ShadowsOfMidgard.Log?.LogError(
                $"[SoM] Exception in {site} (further occurrences suppressed) - the affected creature is left " +
                $"entirely to vanilla for this tick: {ex}");
        }

        /// <summary>Clears the suppression set so a reload reports fresh failures. Teardown only.</summary>
        public static void ResetErrorSuppression() => _reported.Clear();
    }
}
