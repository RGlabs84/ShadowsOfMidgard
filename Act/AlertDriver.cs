using System;
using System.Collections.Generic;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // THE ALERT DRIVER - AND THE DELETION OF v1's IsAlerted PATCH
    // =====================================================================================
    //
    // v1 patched BaseAI.IsAlerted() and returned a value SoM computed
    // (_legacy/Patches/BaseAI_StealthBrain_IsAlerted_Patch.cs). That is the second-largest defect in
    // the mod's history, and this file is what replaces it. v2 installs NO patch on IsAlerted at all;
    // it calls the real BaseAI.Alert() and BaseAI.SetAlerted(bool), debounced, and lets vanilla's own
    // alert machinery run end to end.
    //
    // -------------------------------------------------------------------------------------
    // WHY THE PATCH HAD TO GO. THE ONE-LINE VERSION.
    // -------------------------------------------------------------------------------------
    //     public void Alert() {
    //         if (m_nview.IsValid() && !IsAlerted()) { ... }     // decompile L5330-5332
    //     }
    //
    // Alert() is PUBLIC and gated on the getter. Force the getter to return a computed value and you
    // have not "made the creature look alerted" - you have DISABLED Alert() for every caller in the
    // game, including vanilla's own and including other mods'. A getter override is not a display
    // filter; it is a lock on the setter. Facts §1.2.
    //
    // Everything below is a real vanilla mechanism that reads IsAlerted() or is driven by
    // SetAlerted(), with the decompile line, and every one of them is repaired by deleting one patch:
    //
    //   ALERT REPLICATION       SetAlerted writes m_nview.GetZDO().Set(ZDOVars.s_alert) when owner
    //                           (L5359-5361) and BaseAI.UpdateAI re-reads it into m_alerted for every
    //                           non-owner every frame (L4113-4117). v1's computed getter was
    //                           per-client and never touched the ZDO, so two players looking at one
    //                           greydwarf disagreed about whether it was alerted.
    //   THE ANIMATOR BOOL       SetAlerted does m_animator.SetBool("alert", m_alerted) (L5358). It is
    //                           the ONLY writer. A computed getter changes no animation at all.
    //   AGGRO ROARS / EFFECTS   m_alertedEffects.Create(...) (L5363) and the one-shot
    //                           m_alertedMessage MessageHud broadcast (L5372-5377), both inside the
    //                           setter, both behind the `m_alerted != alert` transition test.
    //   BOSS COUNTING           The activeBosses global key is incremented and decremented inside
    //                           SetAlerted (L5367-5371). Neuter Alert() and boss music, boss HUD and
    //                           the active-boss count all stop tracking.
    //   GIVE-UP AND LEASH       MonsterAI.UpdateTarget's whole give-up block is entered on
    //                           `if (IsAlerted() || m_targetCreature != null)` (L5940) and exits by
    //                           calling SetAlerted(false) itself (L5945). MonsterAI.UpdateAI's flee
    //                           and idle branches read it too (L5991, L5997). A forced getter meant
    //                           vanilla could neither enter nor leave its own give-up state.
    //   TAMING                  Tameable's progress gate is `... && !m_monsterAI.IsAlerted()`
    //                           (L27295); MakeTame calls SetAlerted(false) (L5841). Forcing the
    //                           getter true stalls taming forever with no diagnostic.
    //   SNEAK XP                Player.OnSneaking gives full Sneak XP only when
    //                           BaseAI.InStealthRange(this) (L21793-21798), and InStealthRange
    //                           returns false the moment ANY enemy in range answers IsAlerted()
    //                           (L5382-5399). v1's getter therefore rewrote every player's skill gain
    //                           as a side effect of one creature's detection level.
    //   THE BACKSTAB EXPLOIT    Character.RPC_Damage grants the backstab multiplier on
    //                           `!m_baseAI.IsAlerted() && hit.m_backstabBonus > 1f` (L8740). A getter
    //                           that answers from SoM's own detection model is a direct, client-side
    //                           damage multiplier switch.
    //   CROSS-CLIENT EnemyHud   EnemyHud.UpdateHuds lights m_alerted from IsAlerted() and m_aware
    //                           from HaveTarget() (L38577-38580), and TestShow keeps a boss HUD up on
    //                           IsAlerted() (L38484). Computed per client, the two players in the
    //                           acceptance test see different icons on the same creature.
    //
    // -------------------------------------------------------------------------------------
    // WHY DRIVING THE REAL Alert() IS SAFE FROM ANY PEER - the objection, answered.
    // -------------------------------------------------------------------------------------
    // Alert() ROUTES ITSELF. Verbatim (L5330-5336):
    //
    //     public void Alert() {
    //         if (m_nview.IsValid() && !IsAlerted()) {
    //             if (m_nview.IsOwner()) SetAlerted(alert: true);
    //             else                   m_nview.InvokeRPC("Alert");
    //         }
    //     }
    //
    // So the call site does not have to own the creature: vanilla forwards to the owner by RPC and
    // the alert replicates the way the base game intends, rather than being invented per client. This
    // is not a loophole - it is the shape vanilla itself uses. BaseAI.AggravateAllInArea (L5588-5597)
    // walks BaseAIInstances, which is every LOADED AI regardless of ownership, and calls Alert() on
    // each; SpawnArea (L3512) and the boss spawner (L117287) do the same on freshly instantiated
    // creatures. AllyCall leans on exactly this precedent.
    //
    // THE DE-ALERT HAS NO SUCH ROUTE. There is no RPC_SetAlerted(false). SetAlerted only writes the
    // ZDO when `m_nview.IsOwner()` (L5359), and BaseAI.UpdateAI overwrites a non-owner's m_alerted
    // from the ZDO on the very next frame (L4113-4117). So lowering is OWNER-ONLY, and this file
    // enforces that separately from the raise. The asymmetry is vanilla's, not SoM's.
    //
    // -------------------------------------------------------------------------------------
    // SetAlerted IS VIRTUAL. BIND THE BEHAVIOUR, NOT THE BASE BODY. (Facts §1.3.)
    // -------------------------------------------------------------------------------------
    // `protected virtual void SetAlerted(bool)` at L5353, overridden by MonsterAI at L6513:
    //
    //     protected override void SetAlerted(bool alert) {
    //         if (alert) m_timeSinceSensedTargetCreature = 0f;
    //         base.SetAlerted(alert);
    //     }
    //
    // Under the publicized assembly this is a plain virtual call - no AccessTools, no delegate - and
    // the call below dispatches to MonsterAI's override, which is what we want: the override is what
    // keeps vanilla's own 30 s give-up timer honest. Do not "optimise" this into a base-body call and
    // do not assume the base body is what runs; another mod may override it further.
    //
    // -------------------------------------------------------------------------------------
    // THE RESTRAINT RULES. Read these before changing any branch below.
    // -------------------------------------------------------------------------------------
    //  R1. SoM LOWERS ONLY AN ALERT SoM RAISED (<see cref="CreatureState.DrivenAlert"/>). A creature
    //      alerted by damage, by a projectile, by AggravateAllInArea or by another mod belongs to
    //      whoever raised it, and vanilla's own give-up block (L5940-5949) is what lowers it. Clearing
    //      somebody else's alert every half second is a fight SoM would lose noisily - and loudly,
    //      because every flip fires an animator write, a ZDO revision bump and possibly an
    //      m_alertedEffects spawn.
    //  R2. SoM DOES NOT LOWER WHILE VANILLA HOLDS A TARGET. `m_targetCreature != null` is vanilla
    //      stating that it wants this creature alerted; it re-alerts on damage (MonsterAI.OnDamaged,
    //      L5800-5806) and clears the alert itself when its own timers expire. SoM stands down.
    //  R3. IF THE ALERT CAPABILITY DID NOT BIND, THIS FILE DOES NOTHING AT ALL and vanilla owns
    //      alertness end to end. Cross-cutting rule 8: the failure floor is vanilla. There is no
    //      fallback rung here on purpose - the only conceivable one is v1's forced getter, which is
    //      the thing this file exists to delete.
    //  R4. RAISING IS NOT DEBOUNCED AWAY WHEN IT IS FREE. Alert() self-gates on !IsAlerted(), so the
    //      driver checks IsAlerted() FIRST and returns without consuming the debounce when there is
    //      nothing to do. Consuming it there would let a creature that is merely staying alerted
    //      block its own de-alert half a second later, for no reason.
    //
    // THREADING. Main thread only - Unity components, animator writes and ZDO writes.
    // ALLOCATION. None on any path except the one-shot error reporter.
    // =====================================================================================

    /// <summary>
    /// Turns "SoM thinks this creature should (not) be alerted" into vanilla's own
    /// <c>BaseAI.Alert()</c> / <c>BaseAI.SetAlerted(false)</c>, debounced and heavily restrained.
    /// The single writer of <see cref="CreatureState.DrivenAlert"/> and
    /// <see cref="CreatureState.LastAlertDriveTime"/>.
    /// </summary>
    public static class AlertDriver
    {
        // =============================================================================
        // DEBOUNCE
        // =============================================================================

        /// <summary>
        /// Minimum seconds between two SoM-driven alert TRANSITIONS on one creature.
        ///
        /// WHY A DEBOUNCE IS NEEDED AT ALL, GIVEN VANILLA IS ALREADY IDEMPOTENT. Both vanilla entry
        /// points self-gate - <c>Alert()</c> on <c>!IsAlerted()</c> (L5332) and <c>SetAlerted</c> on
        /// <c>m_alerted != alert</c> (L5355) - so a repeated call in the SAME direction already costs
        /// one bool compare. What is NOT free is FLAPPING: a creature whose detection sits on a
        /// threshold would alternate, and every alternation is an animator SetBool, a ZDO
        /// <c>Set(s_alert)</c> (which bumps DataRevision and therefore forces a full-ZDO resend -
        /// <c>ZDO.Serialize</c> sends the whole field set, every time), an <c>m_alertedEffects</c>
        /// spawn on the way up, and for a boss a global-key read-modify-write. This interval is the
        /// anti-flap hold, and it is applied to the CHANGE, not to the call.
        ///
        /// WHY 0.5 SECONDS. It has to sit above the scheduler's fastest per-creature evaluation
        /// period so that a near-tier creature evaluated at 20 Hz can emit at most two alert writes a
        /// second instead of twenty; and it has to stay below anything a player can perceive as a
        /// delay in a creature reacting. Half a second is comfortably both. It is deliberately the
        /// same order as <see cref="StealthConfigModel.AlertedLosRecheckInterval"/> (0.5 s), which is
        /// the fastest rate at which the underlying LOS fact can actually change - debouncing faster
        /// than the input can move would be debouncing nothing.
        ///
        /// THE ONE COST, STATED PLAINLY: a de-alert immediately followed by a genuine re-detection is
        /// delayed by up to half a second. That is precisely the flap the interval exists to absorb,
        /// and the state ladder's own hysteresis (Suspicious 0.15 / Alerted 0.40 / Engaged 0.75, with
        /// the give-up horizon at 8 s) means it is very nearly unreachable in play.
        /// </summary>
        public const float MinDriveInterval = 0.5f;

        // =============================================================================
        // COUNTERS - diagnostics only
        // =============================================================================

        private static int _raises;
        private static int _lowers;
        private static int _blockedByVanillaTarget;
        private static int _blockedNotOurs;

        /// <summary>Alert raises SoM has driven this session.</summary>
        public static int Raises => _raises;

        /// <summary>De-alerts SoM has driven this session.</summary>
        public static int Lowers => _lowers;

        // =============================================================================
        // AVAILABILITY
        // =============================================================================

        /// <summary>
        /// Whether SoM may touch alert state at all. False ⇒ every method here is a no-op and
        /// vanilla owns alertness entirely (restraint rule R3).
        ///
        /// <see cref="VanillaBind.AlertDriveAvailable"/> requires all three of <c>Alert()</c>,
        /// <c>SetAlerted(bool)</c> and <c>IsAlerted()</c>. The gate is deliberately all-or-nothing:
        /// with <c>SetAlerted</c> missing SoM could escalate creatures but never de-escalate them,
        /// leaving them pinned at Alerted - permanently MORE perception than vanilla, which
        /// cross-cutting rule 8 forbids. Half the capability is worse than none.
        /// </summary>
        public static bool Available => VanillaBind.AlertDriveAvailable;

        // =============================================================================
        // WHAT SoM WANTS
        // =============================================================================

        /// <summary>
        /// Whether SoM's model says this creature should be alerted right now.
        ///
        /// ACROSS ALL TRACKED PLAYERS, NOT PER DECISION. This is the one place where v2's per-pair
        /// model has to collapse back to a per-creature fact, because vanilla's <c>m_alerted</c> is a
        /// single bool on the creature and cannot be per player. A creature that can see player B is
        /// alerted, full stop, whatever its player-A evaluation concluded - so the answer is taken
        /// from <see cref="TrackTable.HighestState"/> and never from one decision. Driving from a
        /// single decision would make the creature's alert state depend on which track the scheduler
        /// happened to apply last, which is an iteration-order-dependent behaviour and exactly the
        /// class of defect the per-track rewrite exists to remove.
        ///
        /// <c>SoM_ForceAlert</c> is OR-ed in explicitly rather than relied on through the tracks.
        /// <c>Perception.ApplyForceAlert</c> does raise the rung on every track it touches, but a
        /// creature with NO tracks at all - nobody in range yet - has no rung to raise, and a sibling
        /// mod that asked for a forced alert means it regardless of who is nearby.
        /// </summary>
        public static bool DesiredAlert(CreatureState cs)
        {
            if (cs == null) return false;
            if (cs.DirForceAlert) return true;

            TrackTable tracks = cs.Tracks;
            if (tracks == null) return false;

            return tracks.HighestState() >= VanillaAlertness.Alerted;
        }

        // =============================================================================
        // THE DRIVER
        // =============================================================================

        /// <summary>
        /// Reads <see cref="DesiredAlert"/> and drives it. This is the entry point the act layer
        /// uses; call it once per creature per pass, after the last track has been evaluated.
        /// Returns true when a vanilla call was actually made.
        /// </summary>
        public static bool DriveFromTracks(CreatureState cs, float now)
        {
            return Drive(cs, DesiredAlert(cs), now);
        }

        /// <summary>
        /// Drives <paramref name="wantAlerted"/> into vanilla for <paramref name="cs"/>, subject to
        /// every restraint rule in the file header. Returns true when a vanilla call was actually
        /// made - i.e. when a real transition was requested - and false for "nothing to do", "not
        /// mine to change", "too soon" and every failure.
        ///
        /// Never throws: an exception escaping here reaches the scheduler and, through the patch
        /// layer, vanilla's own AI tick. Reported once per session, then silent.
        /// </summary>
        public static bool Drive(CreatureState cs, bool wantAlerted, float now)
        {
            // R3. No capability, no opinion. Not a degraded mode with a fallback - there is no
            // sanctioned way to influence alert state other than the two vanilla entry points.
            if (!Available) return false;

            // The single global switch. With SoM inert the game must be byte-for-byte vanilla, and
            // that is only testable if every entry point tests exactly this one flag.
            if (!Runtime.Perceiving) return false;

            // Not retired, owned by this peer, not exempt, tracks rented, components alive, view
            // valid. One property rather than a checklist, so no call site can forget a condition -
            // v1 spread the equivalent tests across seven patches and two of them omitted the
            // exemption check entirely.
            if (cs == null || !cs.Drivable) return false;

            // Runtime.Guard/GuardBool take delegates and would allocate a closure per call to capture
            // `cs`, `wantAlerted` and `now`; this runs once per creature per pass at the design
            // ceiling of 200 creatures, so the closure would be the allocation budget. Hand-written
            // try/catch with a throttled reporter is the pattern StealthBrain, Perception and the
            // registry all settled on for the same reason.
            try
            {
                BaseAI ai = cs.Ai;

                // Unity's overloaded ==, so a destroyed component is caught as well as a null
                // reference. cs.Drivable already implies Alive, but this is the object we are about
                // to make three virtual calls on.
                if (ai == null) return false;

                // Alert() dereferences m_nview unconditionally (L5332) and SetAlerted dereferences it
                // twice (L5359, L5367), so an invalid view is an NRE, not a no-op. Tested against
                // ai.m_nview specifically rather than cs.View: cs.View may have been resolved through
                // GetComponent at registration, and it is ai.m_nview that vanilla will dereference.
                ZNetView nview = ai.m_nview;
                if (nview == null || !nview.IsValid()) return false;

                bool actual = ai.IsAlerted();

                // OWNERSHIP RELEASE. SoM raised this creature's alert, and something else has since
                // cleared it - vanilla's own give-up block, MakeTame, another mod. SoM's claim is
                // stale, so it is dropped here rather than remembered: without this, the next time
                // SoM raised and vanilla lowered, SoM would believe it owned an alert it did not
                // raise and would clear a genuine vanilla alert under rule R1's nose.
                if (cs.DrivenAlert && !actual) cs.DrivenAlert = false;

                return wantAlerted ? DriveUp(cs, ai, actual, now) : DriveDown(cs, ai, actual, now);
            }
            catch (Exception ex)
            {
                ReportOnce("AlertDriver.Drive", ex);
                return false;
            }
        }

        // ---------------------------------------------------------------------------
        // RAISE
        // ---------------------------------------------------------------------------
        private static bool DriveUp(CreatureState cs, BaseAI ai, bool actual, float now)
        {
            // R4. Already alerted: Alert() would no-op on its own gate, so there is nothing to drive
            // and the debounce is deliberately NOT consumed. Note what is also deliberately NOT done
            // here - cs.DrivenAlert is left alone. SoM did not raise this alert and must not later
            // claim the right to clear it (R1).
            if (actual) return false;

            if (now - cs.LastAlertDriveTime < MinDriveInterval) return false;

            // The real thing. Owned ⇒ SetAlerted(true) locally, which writes the ZDO, the animator
            // bool, the alerted effect and the boss count. Not owned ⇒ vanilla RPCs the owner. Either
            // way the alert replicates the way the base game intends.
            ai.Alert();

            cs.DrivenAlert = true;
            cs.LastAlertDriveTime = now;
            _raises++;
            return true;
        }

        // ---------------------------------------------------------------------------
        // LOWER
        // ---------------------------------------------------------------------------
        private static bool DriveDown(CreatureState cs, BaseAI ai, bool actual, float now)
        {
            // Already down. Nothing to do, no debounce consumed.
            if (!actual)
            {
                cs.DrivenAlert = false;
                return false;
            }

            // R1. Not SoM's alert to clear.
            if (!cs.DrivenAlert)
            {
                _blockedNotOurs++;
                return false;
            }

            // R2. Vanilla holds a target and therefore wants this creature alerted. Its own give-up
            // block (L5940-5949) will call SetAlerted(false) when m_timeSinceSensedTargetCreature
            // passes 30 s, when m_timeSinceAttacking passes 60 s, or when the creature leaves
            // m_maxChaseDistance - and SoM's sense prefixes are what feed the first of those three,
            // so SoM already influences the outcome through the sanctioned path. Fighting the target
            // holder directly would just make the creature flicker.
            if (VanillaHasTarget(cs))
            {
                _blockedByVanillaTarget++;
                return false;
            }

            if (now - cs.LastAlertDriveTime < MinDriveInterval) return false;

            // OWNER ONLY - there is no de-alert RPC. A non-owner's SetAlerted(false) sets the local
            // m_alerted, fires the animator bool, writes no ZDO (L5359 is owner-gated), and is
            // overwritten from the ZDO by BaseAI.UpdateAI on the very next frame (L4113-4117). The
            // net effect is a one-frame animation flicker and nothing else. cs.Drivable already
            // requires ownership, so this is belt and braces for the window where ownership changed
            // between the registry's validation sweep and now.
            ZNetView nview = ai.m_nview;
            if (nview == null || !nview.IsOwner()) return false;

            // Virtual. MonsterAI's override runs (L6513); its `if (alert) ...` guard means the
            // false case falls straight through to the base body, which is the transition-gated
            // block that owns the ZDO write, the animator and the boss count.
            ai.SetAlerted(false);

            cs.DrivenAlert = false;
            cs.LastAlertDriveTime = now;
            _lowers++;
            return true;
        }

        // =============================================================================
        // ONE-WAY RAISE - the ally-call entry point
        // =============================================================================

        /// <summary>
        /// Raises a creature's real alert state, for a creature SoM may not own and may not have a
        /// record for. Returns true when <c>Alert()</c> was actually called.
        ///
        /// THIS IS THE ONLY WAY <see cref="AllyCall"/> TOUCHES A RECIPIENT. It is a strict subset of
        /// <see cref="Drive"/> - raise only, never lower - because a called-to ally is being told
        /// "something is happening over here", which is a vanilla-shaped Alert() and nothing more.
        /// The precedent is vanilla's own <c>BaseAI.AggravateAllInArea</c> (L5588-5597), which walks
        /// every loaded AI regardless of ownership and calls <c>Alert()</c> on each.
        ///
        /// EXEMPTION IS CHECKED HERE, NOT AT THE CALL SITE. A creature another mod marked
        /// <c>SoMStealthExempt</c> must be left entirely alone, and putting the test at the single
        /// point where SoM touches an arbitrary creature means no future caller can forget it. The
        /// live ZDO read is the correct one to use (a sibling may have stamped the flag a moment
        /// ago), and it costs one pre-hashed int lookup off a cached ZNetView.
        ///
        /// The debounce is honoured when the recipient happens to be in SoM's registry, and skipped
        /// when it is not - there is nowhere to keep the timestamp for an unregistered creature, and
        /// a side dictionary keyed on a BaseAI would be a second per-creature lifetime with its own
        /// pruning problem (the leak shape brain survey §4.7 documents in v1). The call rate is
        /// bounded anyway: <see cref="AllyCall"/> performs at most one roster scan per frame and each
        /// caller is rate-limited by <see cref="GroupEvaluator.ALLY_CALL_COOLDOWN"/>.
        /// </summary>
        public static bool RaiseAlert(BaseAI ai, float now)
        {
            if (!Available) return false;
            if (!Runtime.Perceiving) return false;
            if (ai == null) return false;

            try
            {
                if (StealthExemption.IsExempt(ai)) return false;

                CreatureState cs = null;
                bool haveRecord = CreatureRegistry.TryGet(ai, out cs) && cs != null && !cs.Retired;

                if (haveRecord && now - cs.LastAlertDriveTime < MinDriveInterval) return false;

                ZNetView nview = ai.m_nview;
                if (nview == null || !nview.IsValid()) return false;

                // R4 again: already alerted ⇒ Alert() is a no-op, so report "nothing done" and leave
                // the debounce untouched rather than pretending a call happened.
                if (ai.IsAlerted()) return false;

                ai.Alert();

                if (haveRecord)
                {
                    cs.DrivenAlert = true;
                    cs.LastAlertDriveTime = now;
                }

                _raises++;
                return true;
            }
            catch (Exception ex)
            {
                ReportOnce("AlertDriver.RaiseAlert", ex);
                return false;
            }
        }

        // =============================================================================
        // HELPERS
        // =============================================================================

        // Restraint rule R2's test. Routed through BehaviorSystem so that MonsterAI's target is read
        // in exactly one place in the act layer - two readers is two chances to disagree about
        // whether "no target" means null, destroyed or unreadable. Answers TRUE when the target
        // cannot be read at all, because "I cannot tell whether vanilla wants this creature alerted"
        // must resolve to "leave it alerted": that is the direction that changes nothing.
        //
        // =====================================================================================
        // THE ANIMAL CASE, AND WHY IT IS NOT THE SAME AS THE UNREADABLE CASE
        // =====================================================================================
        // "I cannot read the target slot" and "there is no target slot" are different facts with
        // opposite correct answers, and TryGetTarget can only say false for both. An AnimalAI has
        // no m_targetCreature at all, so it answers false, R2 reads that as "vanilla wants this
        // alerted", and DriveDown is blocked on every single visit - forever. SoM could raise an
        // animal's alert and never lower it again, and a creature pinned at Alerted is permanently
        // MORE perception than vanilla, which is the one direction cross-cutting rule 8 forbids
        // outright. It would be silent, too: the only trace is _blockedByVanillaTarget climbing in
        // a debug summary nobody reads.
        //
        // TO BE EXACT ABOUT THE STATUS: that path is not reachable as this build ships, because
        // the only caller of DriveFromTracks is BehaviorSystem.Apply and the only caller of THAT
        // is the MonsterAI.UpdateAI postfix, which an animal never reaches. This is fixed anyway,
        // now, while the reason is in front of us - 2.0.1 admitted animals to the registry and
        // added an animal act patch, so the distance between "unreachable" and "reached" is one
        // future line in P_AnimalAI_UpdateAI, and the failure it produces is invisible.
        //
        // So the no-slot case is answered from the creature's OWN target field instead.
        // AnimalAI.m_target (decompile L3725) is the exact analogue - it is what makes the animal
        // flee at L3789 and what its own calm-down block nulls at L3784 - so reading it asks R2's
        // real question, "does vanilla still want this creature alerted", rather than a proxy for
        // it.
        //
        // A BaseAI subclass that is neither has no notion of a target at all. That answers FALSE,
        // i.e. "vanilla is not holding this alert, SoM may lower it" - safe, because lowering an
        // alert is strictly less perception and because SoM raising one in the first place is what
        // it would be undoing.
        private static bool VanillaHasTarget(CreatureState cs)
        {
            if (!cs.SupportsTargeting)
            {
                AnimalAI animal = cs.Animal;
                if (animal == null) return false;

                // Field access, not a method: AnimalAI does not override GetTargetCreature(), so
                // BaseAI's `return null` (L5567) is what a method call would answer - for every
                // animal, in every state, which is exactly the wrong answer here.
                return animal.m_target != null;
            }

            Character target;
            if (!BehaviorSystem.TryGetTarget(cs, out target)) return true;
            return target != null;
        }

        /// <summary>Drops the session counters. Teardown and world unload only.</summary>
        public static void Clear()
        {
            _raises = 0;
            _lowers = 0;
            _blockedByVanillaTarget = 0;
            _blockedNotOurs = 0;
        }

        /// <summary>One line describing what the driver has done. Allocates - diagnostics only.</summary>
        public static string DebugSummary()
        {
            return $"[SoM/AlertDriver] available={Available} raises={_raises} lowers={_lowers} " +
                   $"blocked(vanillaTarget)={_blockedByVanillaTarget} blocked(notOurs)={_blockedNotOurs} " +
                   $"debounce={MinDriveInterval:F2}s";
        }

        // =============================================================================
        // ERROR REPORTING
        // =============================================================================

        // One line per site, then silence. This is reached once per creature per pass and, through
        // the patch layer, from inside vanilla's AI tick; unthrottled, a driver that throws would
        // produce thousands of identical lines a minute and bury the stack trace worth reading.
        private static readonly HashSet<string> _reported = new HashSet<string>();

        private static void ReportOnce(string site, Exception ex)
        {
            if (!_reported.Add(site)) return;

            ShadowsOfMidgard.Log?.LogError(
                $"[SoM] Exception in {site} (further occurrences suppressed) - alert state for the " +
                $"affected creature is left exactly as vanilla last set it: {ex}");
        }

        /// <summary>Clears the suppression set so a reload reports fresh failures. Teardown only.</summary>
        public static void ResetErrorSuppression() => _reported.Clear();
    }
}
