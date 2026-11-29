using System;
using HarmonyLib;
using UnityEngine;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // REGISTRATION, DEREGISTRATION AND THE DAMAGE HOOK
    // =====================================================================================
    //
    // These three are LATENCY OPTIMISATIONS ONLY, never the authority. CreatureRegistry's periodic
    // sweep over BaseAI.BaseAIInstances is the authority (WP-3), and it will find a creature these
    // patches missed within DiscoverySweepPeriod and drop one they failed to remove within
    // ValidationSweepPeriod. That inversion is deliberate: a registry whose correctness depends on
    // a Harmony patch firing is a registry that is wrong on any build where the patch fails to
    // install, and it fails silently.
    //
    // -------------------------------------------------------------------------------------
    // WHY BaseAI AND NOT Character FOR BOTH ENDS
    // -------------------------------------------------------------------------------------
    // Verified against the decompile rather than assumed, because virtual dispatch decides whether
    // a patch fires at all and Valheim's AI hierarchy is not uniform:
    //
    //   BaseAI.Awake()        L4016  protected VIRTUAL
    //   MonsterAI.Awake()     L5762  protected override, and its FIRST statement is base.Awake()
    //   BaseAI.OnDestroy()    L4059  PRIVATE, non-virtual, and MonsterAI declares no OnDestroy
    //
    // So a patch on BaseAI.Awake fires for MonsterAI (because it chains), and a patch on
    // BaseAI.OnDestroy fires for every BaseAI unconditionally (because nothing hides it).
    //
    // The pragmatic design named Character.OnDestroy for the unregister. That also works -
    // Humanoid.OnDestroy at L12962 does call base.OnDestroy(), which was worth checking, since its
    // sibling Humanoid.OnDamaged at L13242 notoriously does NOT chain and that is what made v1's
    // Character.OnDamaged patch dead code for most of the game. BaseAI.OnDestroy is chosen anyway,
    // for three reasons: it is the exact counterpart of the BaseAI.Awake that registered the
    // creature, it is private and non-virtual so no future override can hide it, and it is where
    // vanilla itself does the symmetric bookkeeping (m_instances.Remove(this)).
    // =====================================================================================

    /// <summary>
    /// Postfix on <c>BaseAI.Awake()</c> (L4016). Registers the creature and subscribes SoM to its
    /// damage events.
    ///
    /// Postfix, not prefix: vanilla's own Awake assigns <c>m_nview</c>, <c>m_character</c> and
    /// <c>m_viewBlockMask</c> (L4019-L4027). A prefix would run before any of them exist and would
    /// register a record whose cached component handles were all null.
    /// </summary>
    [HarmonyPatch(typeof(BaseAI), "Awake")]
    internal static class P_BaseAI_Awake
    {
        [HarmonyPostfix]
        private static void Postfix(BaseAI __instance)
        {
            // NOT gated on Runtime.Perceiving. Registration is bookkeeping, not perception: a
            // creature that spawns while SoM is inert must still be in the registry when SoM comes
            // up, or it stays invisible to the mod until the next discovery sweep. Runtime.Active
            // gates what SoM DOES with the record, which is the thing the acceptance criterion is
            // actually about.
            try
            {
                if (__instance == null) return;

                CreatureState cs = CreatureRegistry.Register(__instance);
                if (cs == null) return;

                DamageHook.Subscribe(cs);
            }
            catch (Exception ex)
            {
                Runtime.ReportFault("P_BaseAI_Awake", ex);
            }
        }
    }

    /// <summary>
    /// Prefix on <c>BaseAI.OnDestroy()</c> (L4059). Drops the registry record so its cached
    /// component handles do not outlive the GameObject.
    ///
    /// Prefix rather than postfix so SoM's own bookkeeping happens while the components are still
    /// resolvable; vanilla's body is one list removal and cannot fail in a way that would make
    /// running first wrong. It returns void, so the original always runs.
    /// </summary>
    [HarmonyPatch(typeof(BaseAI), "OnDestroy")]
    internal static class P_BaseAI_OnDestroy
    {
        [HarmonyPrefix]
        private static void Prefix(BaseAI __instance)
        {
            try
            {
                if (__instance == null) return;
                CreatureRegistry.Unregister(__instance);
            }
            catch (Exception ex)
            {
                Runtime.ReportFault("P_BaseAI_OnDestroy", ex);
            }
        }
    }

    /// <summary>
    /// Postfix on <c>Player.OnSpawned(bool)</c> (L17604). Pokes the player roster so a joining or
    /// respawning player is modelled this frame instead of up to
    /// <see cref="PlayerRegistry.DefaultRefreshInterval"/> later, and runs the LATE half of the
    /// armour-classification trigger pair (see <see cref="P_ZNetScene_Awake"/> for the early half
    /// and for what went wrong while neither existed).
    ///
    /// Latency only, exactly like the two above: the roster refresh is on its own cadence and would
    /// pick the player up regardless.
    ///
    /// THIS IS ALSO THE PATCH THAT PROVES THE `long` PLAYER KEY WORKS. The acceptance case for WP-3
    /// is "a player dies and respawns; the creature's track survives". Respawn mints a new ZDOID and
    /// keeps the same <c>Player.GetPlayerID()</c>, so the roster re-binds the same profile to a new
    /// Player instance under an unchanged key and every creature's track is still keyed to them
    /// (facts §1.6, cross-cutting rule 4).
    /// </summary>
    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned), new Type[] { typeof(bool) })]
    internal static class P_Player_OnSpawned
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            try
            {
                // FIRST, and deliberately ABOVE the Runtime.Active guard below. This is the late
                // armour trigger and it is bookkeeping, not perception: the catalogue is correct
                // whether or not SoM is currently allowed to hold an opinion, and a session that
                // spawns its player while inert must not end up with an empty index for the rest
                // of its life. Same reasoning as the BaseAI.Awake registration postfix above.
                //
                // This is also the trigger that matters most in practice - Jotunn-injected modded
                // items land after ZNetScene.Awake, so the early trigger typically defers and this
                // is the call that actually runs the pass. Idempotent: after a completed pass it
                // returns false immediately, so a player respawning does no work.
                ArmorClassifier.ScanIfNeeded();

                // Only when SoM is up. Unlike creature registration there is nothing to lose by
                // skipping this - the roster sweep is unconditional and runs four times a second.
                if (!Runtime.Active) return;

                PlayerRegistry.RefreshRoster(Time.time);
            }
            catch (Exception ex)
            {
                Runtime.ReportFault("P_Player_OnSpawned", ex);
            }
        }
    }

    // =====================================================================================
    // THE DAMAGE HOOK - REPLACES BOTH OF v1's DAMAGE PATCHES
    // =====================================================================================
    //
    // v1 patched Character.Damage(HitData) AND Character.OnDamaged(HitData). Both were wrong, in
    // different ways, and both are deleted:
    //
    //   Character.Damage(HitData)      L8696. Its whole body is `m_nview.InvokeRPC("RPC_Damage")`.
    //                                  It runs on the ATTACKER's machine at the moment the RPC is
    //                                  SENT, and it fires even for hits RPC_Damage then rejects
    //                                  (dodge, teleporting, PVP off - L8721-8728). Wrong side,
    //                                  wrong time, wrong count.
    //
    //   Character.OnDamaged(HitData)   L9101. `protected virtual`, body EMPTY. Humanoid overrides
    //                                  it at L13242 and does NOT call base. Since the only call
    //                                  site (L8870) dispatches virtually, v1's patch never fired
    //                                  for any Humanoid - i.e. never for greydwarves, draugr,
    //                                  fulings, skeletons, dvergr or trolls. It was dead code for
    //                                  most of the game and nobody noticed for the whole 1.x line.
    //
    // The correct hook is Character.m_onDamaged, and the proof is that VANILLA ITSELF uses it:
    // BaseAI.Awake L4032 does exactly the Delegate.Combine below to receive its own damage events.
    // It is invoked owner-side from Character.RPC_Damage after every rejection test has passed.
    //
    // -------------------------------------------------------------------------------------
    // THIS IS A SYNCHRONISATION, NOT AN ESCALATION. THAT DISTINCTION IS RULE 8.
    // -------------------------------------------------------------------------------------
    // Vanilla's own MonsterAI.OnDamaged (L5800) already runs on every hit:
    //
    //     Wakeup();  SetAlerted(alert: true);  SetTarget(attacker);
    //
    // So a damaged creature is ALREADY fully alerted and already holds the attacker as its target,
    // with no help from SoM. Raising SoM's track to match therefore adds no perception - it removes
    // a CONTRADICTION. Without it, SoM's model would still read Unaware while vanilla was alerted
    // and targeting, and SoM's own CanSeeTarget prefix would then answer "cannot see" into
    // MonsterAI.UpdateTarget, refusing to reset m_timeSinceSensedTargetCreature and making the
    // creature lose the player it is actively being hit by. A stealth mod that makes you invisible
    // WHILE YOU ARE STABBING SOMETHING is not stealth, it is a bug.
    //
    // WHAT IT DELIBERATELY DOES NOT WRITE: CanSee and CanHear. Those are sensing MEASUREMENTS and
    // being hit is not one of them. An archer who shoots from cover raises the creature's state and
    // hands it a position to search, and the creature still cannot see through the wall - which is
    // both correct and the behaviour that makes ranged stealth play work.
    // =====================================================================================

    /// <summary>
    /// Subscribes SoM to <c>Character.m_onDamaged</c> and translates a hit into a track update.
    /// </summary>
    internal static class DamageHook
    {
        /// <summary>
        /// Attaches the handler for one creature. Idempotent per <see cref="CreatureState"/> - the
        /// record carries the flag, so a creature re-registered by the discovery sweep after an
        /// Awake patch already ran does not get a second subscription and therefore does not apply
        /// every hit twice.
        /// </summary>
        internal static void Subscribe(CreatureState cs)
        {
            if (cs == null || cs.DamageHooked) return;
            if (!VanillaBind.DamageHookAvailable) return;

            Character c = cs.Creature;
            if (c == null) return;

            BaseAI ai = cs.Ai;
            if (ai == null) return;

            // ONE closure per creature, allocated once at spawn, never per frame. It is unavoidable:
            // the delegate's signature is (float, Character) and carries no reference to the
            // creature that was hit, so the handler cannot identify itself without capturing.
            //
            // It captures the BaseAI - the smallest, most stable handle - and re-resolves the record
            // through the registry at hit time rather than capturing CreatureState directly. A hit
            // is a rare event so the lookup is free, and capturing the record would pin a specific
            // instance that a re-registration could have replaced, leaving the handler writing into
            // a record nothing else reads. No leak either way: the delegate lives on the Character
            // and dies with it.
            Action<float, Character> handler = (dmg, attacker) => OnHurt(ai, attacker);

            c.m_onDamaged = (Action<float, Character>)Delegate.Combine(c.m_onDamaged, handler);
            cs.DamageHooked = true;
        }

        private static void OnHurt(BaseAI ai, Character attacker)
        {
            try
            {
                if (!Runtime.Perceiving) return;
                if (ai == null || attacker == null) return;

                // Player attackers only. Creature-on-creature damage is vanilla's business and SoM
                // models nothing about it.
                if (!attacker.IsPlayer()) return;

                if (!CreatureRegistry.TryGet(ai, out CreatureState cs) || cs == null) return;

                // THE EXEMPTION FLAG. v1's two damage patches had NO exemption guard at all - the
                // survey confirms all three of its damage/destroy patches ran for exempt creatures.
                // For a mod that stamped a creature exempt precisely to keep SoM out of it, having
                // SoM still rewrite that creature's detection state on every hit is the loudest
                // possible version of the failure the flag exists to prevent.
                if (cs.IsExempt || StealthExemption.IsExempt(ai)) return;

                Character self = cs.Creature;
                if (self == null || self.IsDead() || self.IsTamed()) return;

                // Owner-side only. m_onDamaged is invoked from RPC_Damage, which already returned
                // early for a non-owner (L8716) - so this is belt and braces against a future
                // vanilla change, and it keeps the "SoM writes state only for creatures it owns"
                // invariant true by inspection rather than by trust.
                if (!cs.IsOwner) return;

                TrackTable tracks = cs.Tracks;
                if (tracks == null) return;

                long playerId = PlayerRegistry.IdOf(attacker as Player);
                if (playerId == 0L) return;

                float now = Time.time;
                ref Track trk = ref tracks.GetOrAdd(playerId, now);

                // THE UNDETECTED-KILL COUNTER, and it must sit exactly here: judged against the
                // track state BEFORE the floor-raise below, because the raise makes every hit read
                // as Engaged and the counter could then never move. The health test works because
                // vanilla's ApplyDamage calls SetHealth BEFORE invoking m_onDamaged (decompile
                // L8858/L8874), so on a killing blow the health is already at or below zero when
                // this handler runs. "Undetected" is at most Suspicious: the creature was never
                // sure anyone was there.
                if (trk.State <= VanillaAlertness.Suspicious && self.GetHealth() <= 0f)
                    StealthMetrics.NoteUndetectedKill(playerId);

                StealthConfigModel cfg = SOMConfig.Active;

                // Configured, never a magic number. v1 hardcoded 0.50 in one damage patch and 0.80
                // in the other, so the two disagreed about the same event and the second silently
                // won when both fired. The engaged threshold is the right anchor because it is the
                // rung whose MEANING is "actively fighting this player", which is precisely what
                // vanilla has just asserted by calling SetTarget(attacker).
                float floor = cfg != null ? cfg.EngagedThreshold : 0.75f;
                if (trk.Detection < floor) trk.Detection = floor;

                // EnterState, never `trk.State = ...` - it is the sole thing that zeroes
                // TimeInCurrentState and re-arms the once-per-entry flee roll. Assigning the field
                // directly leaves a creature that has just been hit carrying the state timer of the
                // rung it was on before, and never re-rolls its flee chance.
                if (trk.State < VanillaAlertness.Engaged) trk.EnterState(VanillaAlertness.Engaged);

                // A positional fix, which is what a hit actually gives you. LastSeenTime is stamped
                // so Track.HasEverSeen becomes true: MovementEvaluator only fills a SearchTarget
                // behind that flag, and without it a creature shot from cover by a player it has
                // never laid eyes on would go Engaged with nowhere to go.
                trk.LastKnownPosition = attacker.transform.position;
                trk.TimeSinceSeen = 0f;
                trk.LastSeenTime = now;

                // NOT LastEvalTime. That stamp means "SoM's brain measured this pair" and it is
                // TrackTable's eviction key and SenseGate's has-been-measured test. A hit is an
                // event, not a measurement, and claiming otherwise would let the sense patches
                // start asserting sensing bits that no evaluation ever wrote.
            }
            catch (Exception ex)
            {
                Runtime.ReportFault("DamageHook.OnHurt", ex);
            }
        }
    }
}
