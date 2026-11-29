using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>What SoM has to say about one (observer, target) pair.</summary>
    public enum SenseOpinion
    {
        /// <summary>SoM has nothing to say. The original MUST run (cross-cutting rule 9).</summary>
        None = 0,

        /// <summary>SoM asserts the observer cannot sense the target.</summary>
        No = 1,

        /// <summary>SoM asserts the observer can sense the target.</summary>
        Yes = 2
    }

    // =====================================================================================
    // THE GATE EVERY SENSE PATCH SHARES
    // =====================================================================================
    //
    // v1 wrote this chain out SEVEN times - once per prefix and once per postfix twin - and the
    // copies drifted. Two of them were missing the exemption test entirely (plan, WP-7), one added
    // an IsDead() check the others did not have, and the CanSenseTarget copy grew a "sticky sense"
    // rule the other two never got. Seven copies of a guard chain is seven chances to have a
    // different one, and the survey found three. There is one copy here.
    //
    // -------------------------------------------------------------------------------------
    // THE ASYMMETRY IS THE WHOLE DESIGN. READ THIS BEFORE CHANGING ANY RETURN.
    // -------------------------------------------------------------------------------------
    // A NEGATIVE answer from SoM is always safe to push into vanilla. Vanilla either agreed (no
    // change) or disagreed (SoM perceives LESS), and less is always allowed - the failure floor is
    // vanilla and rule 8 only forbids perceiving MORE.
    //
    // A POSITIVE answer is safe ONLY if SoM evaluated every term vanilla evaluates. Vanilla's
    // CanSeeTarget ends in an unconditional view-block raycast AND a mist gate (API-CORRECTIONS,
    // L4614/L4618). A prefix that writes __result = true and skips the original DELETES both. So a
    // positive is asserted only when the track's sight bit was produced by a real cast and the mist
    // term was genuinely sampled; otherwise SoM returns None and lets vanilla apply its own.
    //
    // This is why the enum has three values and not two. "No opinion" is a real answer and it is
    // the most common one.
    //
    // -------------------------------------------------------------------------------------
    // THE EXEMPTION FLAG. NINE SITES IN v1; THIS IS THE FIRST OF THEM.
    // -------------------------------------------------------------------------------------
    // SoMStealthExempt is how MistsofAvalor and DvergrAllies tell SoM "this creature is mine, do
    // not simulate it". It is load-bearing external contract, not an internal optimisation, and the
    // consequence of missing it is that another mod's creature silently gets two AI brains.
    //
    // It is checked TWICE here, deliberately, and the two are not redundant:
    //
    //   * CreatureState.IsExempt - the cached flag, refreshed on a period by RefreshExemption. It
    //     is what the hot path reads, and it is up to CreatureState.ExemptRecheckInterval stale.
    //   * StealthExemption.IsExempt(BaseAI) - a LIVE ZDO read, taken only when the cached flag says
    //     "not exempt" and SoM is therefore about to override vanilla.
    //
    // The cheap cached test rejects the common case. The live test closes the window in which a
    // creature has just been stamped exempt by another mod and SoM has not re-read it yet - up to a
    // second in which SoM would still be answering for a creature it was told to leave alone. The
    // live read costs a field load and a ZDO int lookup (StealthExemption resolves the ZNetView off
    // the cached handle, not via GetComponent), and it is paid only on the path that is about to
    // take perception away from vanilla. Do not "optimise" it away: the cached flag alone is a
    // race, and the live flag alone puts a ZDO read in front of every rejected creature.
    //
    // v1 additionally checked IsTamed() at every site. Kept - a tamed creature is the player's, its
    // targets are other creatures, and a stealth model that reasons about players has nothing to
    // say about it. CreatureState.Drivable does NOT cover this: it is about whether SoM may DRIVE
    // the creature, and answering a sense query is not driving.
    // =====================================================================================

    /// <summary>
    /// Resolves SoM's opinion about one (observer, target) pair for the three sense prefixes.
    /// Never throws; every failure is <see cref="SenseOpinion.None"/>, which runs vanilla.
    /// </summary>
    public static class SenseGate
    {
        /// <summary>
        /// Resolves the observer's record and the target's player identity, applying every guard
        /// that is common to the three sense patches.
        ///
        /// Returns false - meaning "no opinion, run the original" - for: SoM inert or degraded, a
        /// null observer or target, a target that is not a player, an observer with no registry
        /// record, an observer that is tamed or dead, an EXEMPT observer, an unidentifiable player,
        /// and an observer holding no track for that player.
        /// </summary>
        public static bool TryResolve(BaseAI observer, Character target,
                                      out CreatureState cs, out int slot)
        {
            cs = null;
            slot = -1;

            // The one global switch. With SoM inert the game must be byte-for-byte vanilla, and
            // Degraded means a capability SoM depends on did not bind - in which case SoM cannot
            // prove its answers stay at or below vanilla's and must not give any.
            if (!Runtime.Perceiving) return false;

            // Unity's overloaded ==, not `is null`: a destroyed component is a live managed
            // reference that compares equal to null only through the operator.
            if (observer == null || target == null) return false;

            // Players only. SoM models player stealth; creature-vs-creature perception is vanilla's
            // and stays vanilla's. (The plan explicitly rejected the creature-vs-creature early-out
            // for the same reason - it defeats other mods.)
            if (!target.IsPlayer()) return false;

            // No record means the registry has not reached this creature yet, or it is not one SoM
            // tracks. Either way SoM has nothing measured about it and vanilla runs. Self-healing:
            // the discovery sweep picks it up within CreatureRegistry.DiscoverySweepPeriod.
            if (!CreatureRegistry.TryGet(observer, out cs) || cs == null) return false;

            Character self = cs.Creature;
            if (self == null || self.IsDead() || self.IsTamed()) return false;

            // ---- THE EXEMPTION FLAG. See the header for why both tests are here.
            if (cs.IsExempt) return false;
            if (StealthExemption.IsExempt(observer)) return false;

            // The stable long identity (facts §3). Zero means Player.GetPlayerID() could not answer -
            // an invalid ZNetView on a half-spawned player - and is never a player identity.
            long playerId = PlayerRegistry.IdOf(target as Player);
            if (playerId == 0L) return false;

            TrackTable tracks = cs.Tracks;
            if (tracks == null) return false;

            // No track = this player has never been inside the creature's admission radius, so SoM
            // has measured nothing about the pair. Vanilla decides.
            if (!tracks.TryGet(playerId, out slot)) return false;

            return true;
        }

        /// <summary>
        /// Whether SoM has actually MEASURED this pair, as opposed to merely holding a slot for it.
        ///
        /// A track is created by the scheduler's admission pass the moment a player comes within
        /// range, and its sensing bits are false until the first evaluation - which for a
        /// background-tier creature is up to <see cref="Budget.BackgroundCadence"/> away. Asserting
        /// those pristine falses would blind the creature for that whole window: rule-8 safe, since
        /// it is less perception, but a real behaviour regression that reads as "mobs ignore you for
        /// half a second after you walk up". <see cref="Track.LastEvalTime"/> is stamped only by a
        /// real evaluation, so it is exactly the "has SoM ever answered for this pair" test.
        /// </summary>
        public static bool Measured(in Track trk) => trk.LastEvalTime > 0f;

        /// <summary>
        /// Turns a measured sight bit into an opinion, applying the positive/negative asymmetry.
        ///
        /// <paramref name="mistVision"/> is the creature's effective mist vision. A creature that
        /// sees through mist is unaffected by the mist gate, so its positive is assertable whether
        /// or not SoM could sample the gate at all.
        /// </summary>
        public static SenseOpinion Sight(in Track trk, float now, bool mistVision)
        {
            if (!Measured(in trk)) return SenseOpinion.None;

            // Negative: always assertable. This is also the budget's decay-toward-false landing
            // point - ExpireStaleAnswers has already cleared a positive SoM could not refresh, so a
            // starved creature reads false here and correctly perceives less rather than falling
            // through to a vanilla raycast the budget was trying to avoid (facts §2.8).
            if (!trk.CanSee) return SenseOpinion.No;

            // Positive, but SoM has not re-measured it inside the trust horizon. Do not assert it
            // and do not assert its opposite either - the honest answer is that SoM does not
            // currently know, and rule 9 says the original runs.
            if (!Budget.PositiveIsTrustworthy(in trk, now)) return SenseOpinion.None;

            // Positive with an unsampled mist term is a positive that deleted one of vanilla's
            // tests. Defer (VanillaBind's ParticleMist row documents this as the whole reason the
            // mist capability is TermDegraded rather than Fatal).
            if (!Perception.MayAssertPositiveSight(mistVision)) return SenseOpinion.None;

            return SenseOpinion.Yes;
        }

        /// <summary>
        /// Hearing has no line-of-sight and no mist term - vanilla's CanHearTarget is a distance
        /// comparison against <c>target.GetNoiseRange()</c> with an interior clamp (L4554) - so a
        /// measured positive is fully assertable, subject only to the same freshness horizon.
        /// </summary>
        public static SenseOpinion Hearing(in Track trk, float now)
        {
            if (!Measured(in trk)) return SenseOpinion.None;
            if (!trk.CanHear) return SenseOpinion.No;
            if (!Budget.PositiveIsTrustworthy(in trk, now)) return SenseOpinion.None;
            return SenseOpinion.Yes;
        }

        /// <summary>
        /// The combined answer, which is what <c>CanSenseTarget</c> wants.
        ///
        /// -------------------------------------------------------------------------------------
        /// v1's "STICKY SENSE" RULE IS DELETED HERE, DELIBERATELY. DO NOT PUT IT BACK.
        /// -------------------------------------------------------------------------------------
        /// v1's CanSenseTarget prefix opened with:
        ///
        ///     if (data.CurrentState >= VanillaAlertness.Alerted) { __result = true; return false; }
        ///
        /// - an unconditional true for any alerted creature, regardless of walls, distance or mist.
        /// That is cross-cutting rule 1 exactly ("Never skip the LOS cast because a track is
        /// Alerted... Skipping it latches the creature into seeing through walls forever"), and it
        /// is the single line that made the whole-redesign acceptance case fail:
        ///
        ///     "A alerts a greydwarf, retreats indoors and shuts the door: the greydwarf loses him."
        ///
        /// Under the sticky rule the greydwarf never loses him, because the rule fires before any
        /// geometry is consulted and the creature is alerted precisely BECAUSE it noticed him.
        ///
        /// It existed in v1 to compensate for v1 faking IsAlerted(): with the real alert state
        /// frozen at false, an alerted creature that lost sense for one frame would drop its target
        /// and forget. v2 drives the real Alert()/SetAlerted through AlertDriver, so vanilla's own
        /// give-up timer (m_timeSinceSensedTargetCreature, 30 s) provides the persistence this rule
        /// was faking - correctly, and with a bounded end.
        ///
        /// Alertness still lengthens SoM's LOS recheck period (StealthConfigModel
        /// .AlertedLosRecheckInterval) - a rate limit with bounded staleness - which is the
        /// legitimate version of the same idea and lives in Perception.RefreshLineOfSight.
        /// </summary>
        public static SenseOpinion Sense(in Track trk, float now, bool mistVision)
        {
            if (!Measured(in trk)) return SenseOpinion.None;

            SenseOpinion sight = Sight(in trk, now, mistVision);
            SenseOpinion hearing = Hearing(in trk, now);

            // Either sense asserting Yes carries the disjunction - vanilla's static CanSenseTarget
            // is `CanHearTarget(...) || CanSeeTarget(...)` (L4538/L4542), so one confident positive
            // is enough and the other term cannot take it back.
            if (sight == SenseOpinion.Yes || hearing == SenseOpinion.Yes) return SenseOpinion.Yes;

            // Neither is a confident positive. Both must be confident NEGATIVES for SoM to assert
            // the disjunction is false; if either is None, the term SoM is unsure about could be the
            // one vanilla would answer true on, and asserting false would be claiming knowledge SoM
            // does not have. Rule 9.
            if (sight == SenseOpinion.No && hearing == SenseOpinion.No) return SenseOpinion.No;

            return SenseOpinion.None;
        }

        /// <summary>
        /// The creature's effective mist vision: the vanilla field, plus whatever a directive
        /// profile adds. Read through the resolved snapshot so a profile that grants mist vision is
        /// honoured, and never the raw field alone.
        ///
        /// Reconstructed from <see cref="CreatureState"/>'s cached primitives rather than by
        /// re-resolving the ZDO, because this is on the 20 Hz path and directives essentially never
        /// change after spawn. Same reasoning, and the same staleness bound, as
        /// <c>Scheduler.ResolveDirectives</c>' reconstruction branch.
        /// </summary>
        public static bool MistVisionOf(CreatureState cs)
        {
            if (cs == null) return false;

            BaseAI ai = cs.Ai;

            // False, not true, when the field cannot be read: false means "this creature IS subject
            // to mist", which is the direction that perceives less (VanillaBind's m_mistVision row).
            bool vanilla = ai != null && VanillaBind.MistVisionReadable && ai.m_mistVision;

            AIProfile profile = string.IsNullOrEmpty(cs.DirProfile)
                ? ProfileTable.Default
                : ProfileTable.Get(cs.DirProfile);

            // OR, never AND: a profile may GRANT mist vision and may never revoke it. Revoking it
            // would let SoM perceive less than vanilla in one direction while hiding a vanilla
            // behaviour in the other - the same rule Directives.MistVision states and enforces.
            return vanilla || (profile != null && profile.MistVision);
        }
    }
}
