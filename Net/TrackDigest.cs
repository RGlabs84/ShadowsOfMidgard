using System;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// One decoded row of a replicated <see cref="TrackDigest"/>: what SOME peer's copy of a
    /// creature last published about ONE player.
    ///
    /// It is a distinct type from <see cref="Track"/> on purpose. A Track is live simulation state
    /// owned by the peer that owns the creature and is rewritten many times a second; a DigestTrack
    /// is a lossy, quantised, deliberately stale snapshot that crossed the wire. Handing out a
    /// <c>ref Track</c> - or even a copy of one - would invite a consumer to treat the replicated
    /// value as authoritative, and would couple the wire format to an internal struct that WP-5 and
    /// WP-6 are free to change. Only the fields below are on the wire; nothing else can be.
    ///
    /// A struct, so a caller cannot be handed a shared mutable instance (cross-cutting rule 10):
    /// every assignment is a copy and there is no reference for two callers to fight over.
    /// </summary>
    public struct DigestTrack
    {
        /// <summary>The tracked player's <c>Player.GetPlayerID()</c>. NEVER a ZDOID - see the
        /// remarks on <see cref="TrackDigest"/> for the two independent reasons.</summary>
        public long PlayerId;

        /// <summary>Detection 0..1, quantised to 1/255 on the wire.</summary>
        public float Detection;

        /// <summary>The alertness rung this creature held for this player.</summary>
        public VanillaAlertness State;

        /// <summary>Whether the publishing peer's last evaluation said "can see".</summary>
        public bool CanSee;

        /// <summary>Whether the publishing peer's last evaluation said "can hear".</summary>
        public bool CanHear;

        /// <summary>Whether the publishing peer's last line-of-sight cast succeeded.</summary>
        public bool HadLos;

        /// <summary>Whether this pair has ever actually been sensed. False means
        /// <see cref="TimeSinceSeen"/> is <see cref="Track.NeverSeen"/> and means nothing else.</summary>
        public bool HasEverSeen;

        /// <summary>
        /// Seconds since this player was last sensed, quantised to
        /// <see cref="TrackDigest.TimeSinceSeenQuantum"/> and saturating at
        /// <see cref="TrackDigest.MaxEncodableAge"/>. <see cref="Track.NeverSeen"/> when
        /// <see cref="HasEverSeen"/> is false.
        /// </summary>
        public float TimeSinceSeen;

        /// <summary>
        /// False on every row this type ever hands back for a question it could not answer.
        /// Check it before reading anything else - the other fields on an invalid row are the
        /// vanilla floor (nothing detected, unaware, never seen), which is a legitimate-looking
        /// answer and would otherwise be indistinguishable from "SoM says this creature is
        /// oblivious to you".
        /// </summary>
        public bool Valid;

        /// <summary>
        /// A freshly defaulted, invalid row at the vanilla floor.
        ///
        /// A PROPERTY, not a static readonly field, for the same reason
        /// <see cref="Directives.Default"/> is: no caller can end up holding a reference to a
        /// shared instance even if this type is ever promoted to a class (rule 10).
        ///
        /// Note <see cref="TimeSinceSeen"/> is <see cref="Track.NeverSeen"/> and not 0.
        /// <c>default(DigestTrack)</c> has 0, and 0 means "sensed this instant" - the direction
        /// that grants MORE perception than the truth, which cross-cutting rule 8 forbids.
        /// </summary>
        public static DigestTrack None => new DigestTrack
        {
            PlayerId = 0L,
            Detection = 0f,
            State = VanillaAlertness.Unaware,
            CanSee = false,
            CanHear = false,
            HadLos = false,
            HasEverSeen = false,
            TimeSinceSeen = Track.NeverSeen,
            Valid = false,
        };
    }

    /// <summary>
    /// The replicated per-creature track digest: ONE <c>byte[]</c> ZDO field
    /// (<see cref="SoMKeys.Digest"/>) carrying a row per tracked player, plus the owner-side
    /// acknowledgement write (<see cref="SoMKeys.Ack"/>).
    ///
    /// =====================================================================================
    /// WHY ONE byte[] FIELD AND NOT N SCALAR FIELDS
    /// =====================================================================================
    /// Every <c>ZDO.Set</c> that changes a value calls <c>IncreaseDataRevision()</c>
    /// (assembly_valheim L62371-62377 for the byte[] overload), and <c>ZDO.Serialize</c> writes the
    /// WHOLE field set - every float, vec3, quaternion, int, long, string and byte array on that
    /// ZDO - on every send (L62731-62775). So the cost of replicating a creature is dominated by
    /// how often its revision moves, not by how many bytes changed. N scalar fields for N players
    /// is therefore N times the revision churn for exactly the same information, and each of those
    /// N bumps resends everything vanilla already had on the ZDO too. One field, written rarely, is
    /// strictly cheaper than N fields written rarely, and dramatically cheaper than N fields
    /// written eagerly.
    ///
    /// =====================================================================================
    /// WHY THE PLAYER KEY IS A long AND CAN NEVER BE A ZDOID - TWO INDEPENDENT REASONS
    /// =====================================================================================
    /// 1. <c>Game.SpawnPlayer</c> instantiates a FRESH Player prefab on every respawn and calls
    ///    <c>ZNet.SetCharacterID</c> with the new object's ZDOID (verified facts §1.6). A player's
    ///    ZDOID therefore changes every time they die, so a ZDOID-keyed row orphans the instant the
    ///    creature kills the player it was hunting - and a second, empty row appears for the same
    ///    human being.
    /// 2. <c>ZDOID.UserKey</c> is an index into a process-local <c>static List&lt;long&gt;</c>
    ///    (facts §2.2: <c>GetUserID(ushort userKey) =&gt; m_userIDs[userKey]</c>). Writing it into a
    ///    ZDO - which is SAVED - persists a number whose meaning is a property of the process that
    ///    wrote it. Next session the same bytes name a different player. That is the fatal defect in
    ///    the throughput design and it must never be reproduced.
    ///
    /// <c>Player.GetPlayerID()</c> is a <c>long</c> read straight off the ZDO, generated once per
    /// character profile and re-applied by SpawnPlayer, so it survives death, zone unload and
    /// ownership handover. It is the ONLY player identity permitted on the wire (cross-cutting
    /// rule 4).
    ///
    /// =====================================================================================
    /// WIRE LAYOUT - version 1
    /// =====================================================================================
    /// <code>
    ///   byte  0        layout version (see LayoutVersion). A reader that does not recognise it
    ///                  REJECTS the whole digest. It is not the contract version.
    ///   byte  1        creature flags: bits 0-1 = highest alertness rung across all rows,
    ///                  bit 2 = brain off (this creature is exempt), bits 3-7 reserved, written 0.
    ///   byte  2        slot count, 0..MaxSlots.
    ///   then `count` fixed-size slots of SlotBytes each:
    ///     bytes 0-7    player id, little-endian int64
    ///     byte  8      detection, 0..255 == 0..1
    ///     byte  9      row flags: bits 0-1 = alertness rung, bit 2 = CanSee, bit 3 = CanHear,
    ///                  bit 4 = HadLos, bit 5 = HasEverSeen, bits 6-7 reserved, written 0.
    ///     byte  10     time since seen, in TimeSinceSeenQuantum units, 255 == never seen
    /// </code>
    ///
    /// Byte order is written and read BY HAND rather than through <c>BitConverter</c>. BitConverter
    /// is little-endian only on little-endian hosts - <c>BitConverter.IsLittleEndian</c> exists
    /// precisely because that is not guaranteed - and <c>GetBytes</c> allocates. Explicit shifts are
    /// deterministic on every host and allocate nothing.
    ///
    /// THE READER ASSUMES HOSTILE INPUT. This is data off the wire: it may have been written by an
    /// older SoM, a newer SoM, a corrupted save, or something that is not SoM at all. Every read
    /// validates the length against the DECLARED slot count BEFORE indexing, clamps the count, and
    /// rejects an unknown layout version. There is no path here that indexes past the end of an
    /// array, and there is no path that throws.
    ///
    /// =====================================================================================
    /// THE WRITE GATE - WHY IT IS NOT "PUBLISH WHEN ANY BIT CHANGED"
    /// =====================================================================================
    /// A creature standing still has NO other source of revision bumps: <c>ZDO.SetPosition</c> only
    /// bumps the revision when the position actually changes (L62548-62556), so an idle creature's
    /// ZDO is silent on the wire. A digest that republished whenever any quantised byte moved would
    /// give every idle creature a permanent heartbeat and force full-ZDO resends that vanilla would
    /// never make. So the gate is:
    ///
    ///   1. nothing to say and nothing stored          -> never write
    ///   2. stored digest missing / wrong layout / wrong length (the track SET changed) -> write
    ///   3. this record has never published and it has rows                             -> write
    ///   4. the alertness rung moved                                                    -> write
    ///   5. detection moved by at least <see cref="DetectionDelta"/>  -> write, floored at
    ///      <see cref="MinIntervalSeconds"/> so a value oscillating across the threshold cannot
    ///      publish every evaluation
    ///   6. anything else differs and it has been quiet for <see cref="MaxStaleSeconds"/> -> write
    ///   7. otherwise                                                                    -> silent
    ///
    /// Rule 4 has no rate limit because the rung is the coarse, player-visible fact (it is what
    /// drives the enemy HUD icon) and it already has hysteresis in the ladder, so it cannot chatter.
    /// Rule 6 is what stops a slowly drifting value from being invisible forever, and it costs a
    /// full byte compare only once per <see cref="MaxStaleSeconds"/> per creature.
    ///
    /// The gate reads <see cref="CreatureState.PublishedDetection"/>,
    /// <see cref="CreatureState.PublishedState"/> and <see cref="CreatureState.LastPublishTime"/>,
    /// which exist for exactly this and are remembered per record rather than decoded back off the
    /// ZDO - decoding the previous digest every tick to decide whether to encode one is the cost the
    /// gate exists to avoid.
    ///
    /// =====================================================================================
    /// THREADING AND OWNERSHIP
    /// =====================================================================================
    /// Main thread only. Every write is owner-gated, idempotent and an ABSOLUTE assignment - the
    /// digest is rebuilt from the creature's live tracks and stamped whole. There is no
    /// read-modify-write anywhere in this file, because a read-modify-write over a replicated field
    /// resolves two peers' opinions in an order nobody controls.
    /// </summary>
    public static class TrackDigest
    {
        // =============================================================================
        // LAYOUT
        // =============================================================================

        /// <summary>
        /// The wire layout version. NOT <see cref="SoMKeys.ContractVersion"/>: the byte layout may
        /// change without the interop contract changing (a consumer never parses these bytes; it
        /// asks <see cref="SoMInterop"/>), and the contract may change without the layout changing.
        /// Conflating the two would force a contract bump for an internal encoding tweak and would
        /// make every consumer's version check lie.
        ///
        /// A reader that does not recognise the value rejects the digest outright rather than
        /// guessing at a layout. Rejecting reads as "SoM has published nothing about this creature",
        /// which is the vanilla floor.
        /// </summary>
        public const byte LayoutVersion = 1;

        /// <summary>Bytes before the first slot: version, creature flags, slot count.</summary>
        public const int HeaderBytes = 3;

        /// <summary>Bytes per slot: 8 id + 1 detection + 1 flags + 1 age.</summary>
        public const int SlotBytes = 11;

        /// <summary>
        /// Hard ceiling on encoded rows. Taken from <see cref="TrackTable.MaxCapacity"/> so there is
        /// exactly one number in the mod: a table can never hold more tracks than the digest can
        /// carry, and the count field can never overflow the byte it lives in.
        /// </summary>
        public const int MaxSlots = TrackTable.MaxCapacity;

        /// <summary>Largest digest this build will ever write. 355 bytes at 32 slots.</summary>
        public const int MaxBytes = HeaderBytes + MaxSlots * SlotBytes;

        // Row flag bits. The rung lives in the low two bits of the same byte as the sense flags
        // because a rung is 0..3 and a byte with three spare bits is free; a separate byte per row
        // would be 32 more bytes on the wire for two bits of information.
        private const int StateMask = 0x03;
        private const int FlagCanSee = 1 << 2;
        private const int FlagCanHear = 1 << 3;
        private const int FlagHadLos = 1 << 4;
        private const int FlagHasEverSeen = 1 << 5;

        // Creature flag bits (header byte 1).
        private const int FlagBrainOff = 1 << 2;

        /// <summary>
        /// Wire quantum for <see cref="DigestTrack.TimeSinceSeen"/>, in seconds.
        ///
        /// A quarter second against behavioural horizons measured in whole seconds (the default
        /// search window is 4 s and give-up is 8 s), so the quantisation can never move a creature
        /// across a threshold a player could perceive, and it fits the whole useful range into one
        /// byte instead of four.
        /// </summary>
        public const float TimeSinceSeenQuantum = 0.25f;

        // 255 is the "never seen" sentinel, so 254 is the largest real value.
        private const byte NeverSeenCode = 255;

        /// <summary>
        /// The largest age this layout can carry, 63.5 s. Anything older saturates here.
        ///
        /// Saturating rather than widening the field is deliberate: every consumer of an age -
        /// give-up, search expiry, the HUD - has already made its decision long before 63 s, so the
        /// extra byte per row would buy a distinction nothing can act on.
        /// </summary>
        public const float MaxEncodableAge = 254 * TimeSinceSeenQuantum;

        // =============================================================================
        // PUBLISH POLICY
        // =============================================================================

        /// <summary>
        /// How far the highest per-track detection must move before the digest is republished.
        ///
        /// 0.05 against a 0..1 scale whose escalation thresholds are 0.15 / 0.40 / 0.75: twenty
        /// steps across the whole range and at least three inside the narrowest band, so a remote
        /// client's stealth gem moves smoothly while an idle creature stays completely silent on
        /// the wire. It is comfortably coarser than the 1/255 wire quantum, so the gate is never
        /// deciding on quantisation noise.
        /// </summary>
        public const float DetectionDelta = 0.05f;

        /// <summary>
        /// Floor on the interval between two detection-driven publishes. A detection value sitting
        /// exactly on the delta boundary would otherwise republish on every evaluation - up to
        /// 20 Hz per creature - which is the churn this whole gate exists to prevent. Rung changes
        /// and track-set changes bypass this floor; they cannot chatter.
        /// </summary>
        public const float MinIntervalSeconds = 0.25f;

        /// <summary>
        /// How long a digest may be quietly out of date before a byte-exact comparison is run and a
        /// differing digest is republished.
        ///
        /// This is the safety net under the delta gate: a value drifting by less than
        /// <see cref="DetectionDelta"/> forever would otherwise never reach a remote peer. Five
        /// seconds is shorter than any horizon a player perceives as memory (give-up is 8 s) and
        /// long enough that the byte compare is free.
        ///
        /// NOTE THAT IT IS NOT A HEARTBEAT. A digest that is byte-identical to what is stored is
        /// never rewritten, no matter how old, so a creature nobody is near produces exactly zero
        /// replication traffic forever.
        /// </summary>
        public const float MaxStaleSeconds = 5f;

        // =============================================================================
        // SCRATCH
        // =============================================================================

        // The encode buffer. Reused, never handed out, never stored anywhere.
        //
        // THIS BUFFER MUST NEVER REACH A ZDO. ZDO.Set(int, byte[]) stores the REFERENCE
        // (ZDOExtraData.Set -> BinarySearchDictionary.SetValue), and ZDO.GetByteArray hands that
        // same reference back to anybody who asks. Passing the scratch would publish a live
        // mutable buffer that the next creature's encode silently rewrites - one creature's digest
        // appearing on another creature's ZDO, changing under the reader, with no diagnostic. That
        // is precisely the shared-mutable-scratch hazard of cross-cutting rule 10, and it is why
        // every actual publish copies into a fresh, exact-size array.
        //
        // Main thread only, like the rest of SoM's shared state.
        private static readonly byte[] _scratch = new byte[MaxBytes];

        // =============================================================================
        // WRITE SIDE - the only code in SoM that writes SoM_Digest or SoM_Ack
        // =============================================================================

        /// <summary>
        /// The scheduler's single replication call for one creature: acknowledge first, then
        /// publish. Returns true when anything was actually written to the ZDO.
        ///
        /// Acknowledge runs first, and unconditionally of the digest gate, because the ack answers
        /// "did SoM reach this creature at all" - which is exactly the question a consumer needs
        /// answered for a creature SoM decided to stand aside from, i.e. the case where no digest
        /// will ever be written.
        ///
        /// Never throws.
        /// </summary>
        public static bool Replicate(CreatureState st, float now)
        {
            bool acked = Acknowledge(st);
            bool published = Publish(st, now);
            return acked || published;
        }

        /// <summary>
        /// Writes <see cref="SoMKeys.Ack"/> = <see cref="SoMKeys.ContractVersion"/> once, for a
        /// creature that carries at least one interop key and that this peer owns. Returns true
        /// only when a write actually happened.
        ///
        /// =====================================================================================
        /// THIS IS THE ACKNOWLEDGING WRITER. THE PURE RESOLVER IS <see cref="ReadAck(ZDO)"/>.
        /// =====================================================================================
        /// The split is load-bearing and the plan is explicit about it: a consumer reading SoM's
        /// state must never cause SoM to write. If the read path could ack, then a consumer polling
        /// "has SoM acknowledged this creature yet" would ack it by asking, the answer would always
        /// be yes, and the whole channel would be a mirror rather than a probe. Nothing outside this
        /// method writes the ack key - <see cref="SoMInterop"/> exposes only the pure read.
        ///
        /// WHY IT IS NOT WRITTEN WHILE DEGRADED. <see cref="Runtime.Perceiving"/> false means SoM
        /// resolves every creature to "brain off" and honours no directive (Directives precedence
        /// rule 0). Acking then would tell a consumer its directives are being honoured when they
        /// are being ignored - the exact silent failure this channel exists to eliminate. Leaving
        /// the ack at 0 makes a degraded SoM indistinguishable from an absent one, which is honest,
        /// and the consumer's own `ack == 0` branch already handles it loudly.
        ///
        /// WHY IT IS NOT WRITTEN FOR CREATURES WITH NO KEYS. Roughly every creature in a world
        /// carries none, and an ack on each would add a ZDO int - and a revision bump - to the whole
        /// population to answer a question nobody asked. The presence probe costs a handful of
        /// hashed lookups per creature per visit until the ack lands, and it short-circuits on the
        /// already-cached exemption flag, which covers the entire population both known consumers
        /// actually stamp.
        ///
        /// WHY THE PROBE IS REPEATED RATHER THAN LATCHED. MistsofAvalor re-stamps on a ~0.2 s timer
        /// and has an explicit repair pass for creatures whose Awake beat their ZNetView; a
        /// creature that carried no keys on its first visit can carry them on its tenth. Latching
        /// "no keys" would permanently refuse to acknowledge exactly the creatures that lost the
        /// spawn race - the population the repair pass exists to rescue.
        ///
        /// Never throws.
        /// </summary>
        public static bool Acknowledge(CreatureState st)
        {
            try
            {
                if (st == null || st.Retired) return false;
                if (st.AckWritten) return false;

                // Rule 8: a degraded SoM makes no claims. See the remarks above.
                if (!Runtime.Perceiving) return false;

                // Owner-gated. A non-owner's write would be local-only and overwritten by the
                // owner's next send, so it would be a claim this peer cannot keep.
                if (!st.IsOwner || !st.ViewValid) return false;

                ZDO zdo = st.Zdo;
                if (zdo == null) return false;

                // The cached exemption flag first: it is already refreshed on a period, it costs
                // nothing here, and it is true for the entire population MistsofAvalor and
                // DvergrAllies stamp - so the common interop case never pays the full probe.
                if (!st.IsExempt && !CarriesInteropKeys(zdo)) return false;

                // Read-compare before write. ZDO.Set bumps the data revision on a change, and the
                // ack is a constant, so re-asserting it on a creature that already carries it would
                // resend the whole ZDO for no information at all.
                if (zdo.GetInt(SoMKeys.AckHash, 0) == SoMKeys.ContractVersion)
                {
                    st.AckWritten = true;
                    return false;
                }

                zdo.Set(SoMKeys.AckHash, SoMKeys.ContractVersion);
                st.AckWritten = true;
                return true;
            }
            catch (Exception ex)
            {
                ReportOnce("TrackDigest.Acknowledge", ex);
                return false;
            }
        }

        /// <summary>
        /// Rebuilds this creature's digest from its live tracks and writes it if the gate says the
        /// change is worth a replication bump. Returns true when a write happened.
        ///
        /// Owner-gated, idempotent, absolute assignment. Safe to call every evaluation - the gate is
        /// a handful of float compares plus one hashed ZDO lookup on the overwhelmingly common
        /// "nothing to say" path.
        ///
        /// AN EXEMPT CREATURE PUBLISHES AN EMPTY DIGEST, NOT NOTHING. Exemption can be switched on
        /// at runtime - DvergrAllies flips it from a SetTamed postfix - and a creature that was
        /// being tracked and then opted out would otherwise leave its last digest on the ZDO
        /// forever, so every remote client would keep rendering a detection level for a creature
        /// SoM has stopped simulating. One empty write clears it, and the length gate then keeps it
        /// silent for the rest of the creature's life.
        ///
        /// Never throws.
        /// </summary>
        public static bool Publish(CreatureState st, float now)
        {
            try
            {
                if (st == null || st.Retired) return false;

                // Rule 8: a degraded or inactive SoM publishes nothing. Its tracks are not being
                // advanced, so anything it wrote would be a stale claim that remote peers would
                // render as live.
                if (!Runtime.Perceiving) return false;

                if (!st.IsOwner || !st.ViewValid) return false;

                ZDO zdo = st.Zdo;
                if (zdo == null) return false;

                // An exempt creature has no SoM opinion to publish, by definition. Its table may
                // still hold rows from before it was exempted; they are deliberately not encoded.
                bool brainOff = st.IsExempt;
                TrackTable tracks = brainOff ? null : st.Tracks;

                int count = tracks != null ? tracks.Count : 0;
                if (count > MaxSlots) count = MaxSlots;   // structurally impossible; cheap to be sure

                float best = 0f;
                VanillaAlertness rung = VanillaAlertness.Unaware;
                if (count > 0)
                {
                    if (tracks.TryGetBest(out int bestSlot)) best = tracks.At(bestSlot).Detection;
                    if (float.IsNaN(best) || best < 0f) best = 0f;
                    rung = tracks.HighestState();
                }

                int needed = HeaderBytes + count * SlotBytes;

                // The stored reference, not a copy - GetByteArray hands back what is in the field.
                // Never mutated here; it is somebody else's array as far as this code is concerned.
                byte[] stored = zdo.GetByteArray(SoMKeys.DigestHash);

                // Encode unconditionally into the scratch. It is ~350 byte writes and it makes the
                // stale-drift arm of the gate a straight comparison instead of a second code path
                // that has to decide whether it is worth encoding in order to decide whether to
                // encode.
                Encode(_scratch, tracks, count, rung, brainOff);

                if (!ShouldPublish(st, now, count, best, rung, stored, _scratch, needed)) return false;

                // A FRESH, EXACT-SIZE ARRAY. Never the scratch - see the comment on _scratch.
                byte[] payload = new byte[needed];
                Buffer.BlockCopy(_scratch, 0, payload, 0, needed);

                zdo.Set(SoMKeys.DigestHash, payload);

                st.PublishedDetection = best;
                st.PublishedState = rung;
                st.LastPublishTime = now;
                return true;
            }
            catch (Exception ex)
            {
                ReportOnce("TrackDigest.Publish", ex);
                return false;
            }
        }

        /// <summary>
        /// The gate, written out as the seven ordered rules documented on the type. Split from
        /// <see cref="Publish"/> so the policy is readable as policy and so a future change to it
        /// is a change to one function with no side effects.
        /// </summary>
        /// <param name="stored">The array currently in the ZDO field, or null. Read only.</param>
        /// <param name="encoded">The freshly encoded bytes, valid for <paramref name="needed"/>
        /// bytes. Only rule 6 looks at it.</param>
        private static bool ShouldPublish(CreatureState st, float now, int count, float best,
                                          VanillaAlertness rung, byte[] stored, byte[] encoded, int needed)
        {
            // 1. Nothing to say and nothing stored. The overwhelming majority of creatures in a
            //    loaded world never meet a player, and they must cost exactly zero bytes.
            if (count == 0 && stored == null) return false;

            // 2. The stored field is absent, from a layout this build does not write, or a
            //    different size - which is precisely how a track being added, evicted or pruned
            //    shows up. The track SET changing is a structural fact, not a value change, so it
            //    is never rate limited: a player who has just walked into a creature's memory needs
            //    their row to exist before its contents can matter.
            if (stored == null || stored.Length != needed ||
                stored.Length < HeaderBytes || stored[0] != LayoutVersion)
                return true;

            // 3. This RECORD has never published. It is a fresh record, so either the creature is
            //    new or this peer just took ownership; either way the stored digest was written by
            //    somebody whose tracks are not ours, and the first evaluation republishes from what
            //    we actually know. Silent when we know nothing - see rule 1.
            if (st.PublishedDetection < 0f) return count > 0;

            // 4. The rung moved. Coarse, player-visible (it drives the enemy HUD icon and vanilla's
            //    own alert state) and hysteretic, so it cannot chatter. No rate limit.
            if (rung != st.PublishedState) return true;

            // 5. Detection moved by at least the delta. Floored, because a value oscillating across
            //    the threshold is the one input that could otherwise publish at evaluation rate.
            if (Mathf.Abs(best - st.PublishedDetection) >= DetectionDelta)
                return now - st.LastPublishTime >= MinIntervalSeconds;

            // 6. Slow drift, or a change in a field the cheap gate does not track (a sense flag, an
            //    age, a non-best row). Only after a quiet period, and only if the bytes genuinely
            //    differ - so a creature whose digest is already correct is never rewritten no
            //    matter how long it has been.
            if (now - st.LastPublishTime >= MaxStaleSeconds)
                return !SameBytes(stored, encoded, needed);

            // 7. Silent.
            return false;
        }

        // =============================================================================
        // ENCODE
        // =============================================================================

        /// <summary>
        /// Writes the digest for <paramref name="tracks"/> into <paramref name="buf"/>. The caller
        /// guarantees <c>buf.Length &gt;= HeaderBytes + count * SlotBytes</c> and
        /// <c>count &lt;= tracks.Count</c>.
        ///
        /// Every byte of every slot is written on every call, including ones whose value happens to
        /// be zero. The buffer is recycled, so a field left alone silently carries the previous
        /// creature's value into this creature's digest - the same discipline
        /// <c>Track.Reset</c> follows and for the same reason. Bytes past
        /// <c>HeaderBytes + count * SlotBytes</c> are deliberately NOT cleared: they are never
        /// copied out, and clearing 350 bytes per creature per evaluation to tidy memory nothing
        /// reads is pure cost.
        /// </summary>
        private static void Encode(byte[] buf, TrackTable tracks, int count,
                                   VanillaAlertness rung, bool brainOff)
        {
            buf[0] = LayoutVersion;

            int creatureFlags = ((int)rung) & StateMask;
            if (brainOff) creatureFlags |= FlagBrainOff;
            buf[1] = (byte)creatureFlags;

            buf[2] = (byte)count;

            int o = HeaderBytes;
            for (int i = 0; i < count; i++)
            {
                // ref, not a copy: Track is a large mutable struct and copying it per row for a
                // read-only encode is the one allocation-free path that is still needlessly slow.
                ref Track t = ref tracks.At(i);

                WriteInt64(buf, o, t.PlayerId);
                o += 8;

                buf[o++] = QuantiseDetection(t.Detection);

                int flags = ((int)t.State) & StateMask;
                if (t.CanSee) flags |= FlagCanSee;
                if (t.CanHear) flags |= FlagCanHear;
                if (t.HadLos) flags |= FlagHadLos;
                if (t.HasEverSeen) flags |= FlagHasEverSeen;
                buf[o++] = (byte)flags;

                buf[o++] = QuantiseAge(t.HasEverSeen, t.TimeSinceSeen);
            }
        }

        // Little-endian by hand. See the layout remarks for why not BitConverter.
        private static void WriteInt64(byte[] buf, int o, long v)
        {
            buf[o + 0] = (byte)v;
            buf[o + 1] = (byte)(v >> 8);
            buf[o + 2] = (byte)(v >> 16);
            buf[o + 3] = (byte)(v >> 24);
            buf[o + 4] = (byte)(v >> 32);
            buf[o + 5] = (byte)(v >> 40);
            buf[o + 6] = (byte)(v >> 48);
            buf[o + 7] = (byte)(v >> 56);
        }

        private static long ReadInt64(byte[] buf, int o)
        {
            return ((long)buf[o + 0])
                 | ((long)buf[o + 1] << 8)
                 | ((long)buf[o + 2] << 16)
                 | ((long)buf[o + 3] << 24)
                 | ((long)buf[o + 4] << 32)
                 | ((long)buf[o + 5] << 40)
                 | ((long)buf[o + 6] << 48)
                 | ((long)buf[o + 7] << 56);
        }

        /// <summary>
        /// Detection to a byte. NaN and negatives resolve to 0, not to a bound: rule 8 says garbage
        /// must never produce MORE perception than the truth, and a NaN would otherwise survive
        /// every comparison a consumer makes because every comparison against NaN is false.
        /// </summary>
        private static byte QuantiseDetection(float d)
        {
            if (float.IsNaN(d) || d <= 0f) return 0;
            if (d >= 1f) return 255;
            return (byte)(int)(d * 255f + 0.5f);
        }

        private static float DequantiseDetection(byte b) => b * (1f / 255f);

        /// <summary>
        /// Age to a byte, with 255 reserved for "never seen". Saturates at
        /// <see cref="MaxEncodableAge"/> rather than wrapping - a wrapped age would report a
        /// creature that has not seen anybody for a minute as having seen them a moment ago, which
        /// is the direction rule 8 forbids.
        /// </summary>
        private static byte QuantiseAge(bool hasEverSeen, float seconds)
        {
            if (!hasEverSeen) return NeverSeenCode;
            if (float.IsNaN(seconds) || seconds <= 0f) return 0;

            float q = seconds / TimeSinceSeenQuantum;
            if (q >= 254f) return 254;
            return (byte)(int)(q + 0.5f);
        }

        private static float DequantiseAge(byte b) =>
            b == NeverSeenCode ? Track.NeverSeen : b * TimeSinceSeenQuantum;

        private static bool SameBytes(byte[] a, byte[] b, int length)
        {
            if (a == null || b == null) return false;
            if (a.Length < length || b.Length < length) return false;

            for (int i = 0; i < length; i++)
                if (a[i] != b[i]) return false;

            return true;
        }

        // =============================================================================
        // PURE READ SIDE - nothing below this line writes anything, ever
        // =============================================================================

        /// <summary>
        /// The acknowledgement this creature carries, or 0 for none.
        ///
        /// PURE. Reading never writes, never registers the creature and never causes SoM to reach
        /// it - that is the entire value of the channel. See <see cref="Acknowledge"/>.
        ///
        /// Interpretation, which is the documented consumer-side contract:
        ///   0                        SoM never resolved this creature. It is absent, degraded,
        ///                            not the owner of this ZDO, or has not reached it yet.
        ///   less than ContractVersion   an older SoM resolved it; directives from a newer contract
        ///                            are being ignored.
        ///   ContractVersion or more  SoM resolved this creature under this contract or a later one.
        /// </summary>
        public static int ReadAck(ZDO zdo)
        {
            if (zdo == null) return 0;

            try
            {
                return zdo.GetInt(SoMKeys.AckHash, 0);
            }
            catch (Exception ex)
            {
                ReportOnce("TrackDigest.ReadAck", ex);
                return 0;
            }
        }

        /// <summary><see cref="Character"/> spelling of <see cref="ReadAck(ZDO)"/>. Pure.</summary>
        public static int ReadAck(Character c) => ReadAck(ZdoOf(c));

        /// <summary>
        /// Whether this ZDO carries at least one key another mod could have written - the four
        /// tier-1 directive keys plus the frozen tier-0 exemption flag.
        ///
        /// SoM's OWN keys (<see cref="SoMKeys.Digest"/>, <see cref="SoMKeys.Ack"/>) are deliberately
        /// not counted. Counting them would make SoM acknowledge its own writes, so the very first
        /// digest would make every creature look like it was carrying a consumer's directives and
        /// the ack would stop meaning anything.
        ///
        /// Presence is tested with the <c>out</c> overloads, which return whether the key EXISTS -
        /// the only vanilla primitive that separates absent from explicitly zero. A consumer that
        /// deliberately writes <c>SoM_ForceAlert = 0</c> to override a profile has stated an opinion
        /// and gets acknowledged for it.
        /// </summary>
        public static bool CarriesInteropKeys(ZDO zdo)
        {
            if (zdo == null) return false;

            try
            {
                if (zdo.GetInt(SoMKeys.ExemptHash, out _)) return true;
                if (zdo.GetInt(SoMKeys.ForceAlertHash, out _)) return true;
                if (zdo.GetInt(SoMKeys.IgnoreLoSHash, out _)) return true;
                if (zdo.GetFloat(SoMKeys.SenseRangeMulHash, out _)) return true;
                if (zdo.GetString(SoMKeys.ProfileHash, out _)) return true;
                return false;
            }
            catch (Exception ex)
            {
                ReportOnce("TrackDigest.CarriesInteropKeys", ex);
                return false;
            }
        }

        /// <summary>
        /// Number of rows in this creature's replicated digest, or 0 when there is no valid digest.
        /// Validated: a truncated or unknown-layout digest reports 0 rather than a count it cannot
        /// back with data.
        /// </summary>
        public static int ReadSlotCount(ZDO zdo)
        {
            byte[] d = Payload(zdo, out int count);
            return d == null ? 0 : count;
        }

        /// <summary>
        /// The highest alertness rung the publishing peer recorded across all rows, as a
        /// <see cref="VanillaAlertness"/> ordinal, or -1 when there is no valid digest.
        ///
        /// Read from the header rather than recomputed over the rows. The two can legitimately
        /// disagree for a digest written by a future layout that carries a rung it does not expose
        /// per row, and the header is the publisher's own statement.
        /// </summary>
        public static int ReadHighestState(ZDO zdo)
        {
            byte[] d = Payload(zdo, out _);
            if (d == null) return -1;
            return d[1] & StateMask;
        }

        /// <summary>
        /// Whether the publishing peer had SoM's brain switched off for this creature (the exemption
        /// flag was set when the digest was written). -1 when there is no valid digest, 1 for off,
        /// 0 for on. A tri-state int rather than a bool because "SoM published nothing" and "SoM
        /// published that the brain is on" are different answers and a bool cannot carry both.
        /// </summary>
        public static int ReadBrainOff(ZDO zdo)
        {
            byte[] d = Payload(zdo, out _);
            if (d == null) return -1;
            return (d[1] & FlagBrainOff) != 0 ? 1 : 0;
        }

        /// <summary>
        /// Decodes the row for <paramref name="playerId"/> out of the replicated digest.
        ///
        /// Returns false - and a freshly defaulted <see cref="DigestTrack.None"/> - for a null ZDO,
        /// an absent digest, a malformed digest, an unknown layout version, a zero player id and a
        /// player this creature is not tracking. Every one of those is a complete answer meaning
        /// "SoM has published nothing about that pair" (cross-cutting rule 9).
        ///
        /// Allocation-free: <c>GetByteArray</c> returns the stored reference and the decode is index
        /// arithmetic, so this is safe to call from a HUD every frame.
        /// </summary>
        public static bool TryReadTrack(ZDO zdo, long playerId, out DigestTrack track)
        {
            track = DigestTrack.None;
            if (playerId == 0L) return false;

            try
            {
                byte[] d = Payload(zdo, out int count);
                if (d == null) return false;

                for (int i = 0; i < count; i++)
                {
                    int o = HeaderBytes + i * SlotBytes;
                    if (ReadInt64(d, o) != playerId) continue;

                    track = DecodeSlot(d, o);
                    return true;
                }

                return false;
            }
            catch (Exception ex)
            {
                ReportOnce("TrackDigest.TryReadTrack", ex);
                track = DigestTrack.None;
                return false;
            }
        }

        /// <summary><see cref="Character"/> spelling of <see cref="TryReadTrack(ZDO, long, out DigestTrack)"/>.</summary>
        public static bool TryReadTrack(Character c, long playerId, out DigestTrack track)
            => TryReadTrack(ZdoOf(c), playerId, out track);

        /// <summary>
        /// Decodes row <paramref name="index"/> of the digest, for enumerating what a creature knows
        /// without knowing who to ask about. Row order is the publisher's table order and is NOT a
        /// handle - it changes whenever a track is added, evicted or pruned, exactly like
        /// <see cref="TrackTable"/>'s slot indices. Carry the <see cref="DigestTrack.PlayerId"/>.
        /// </summary>
        public static bool TryReadSlot(ZDO zdo, int index, out DigestTrack track)
        {
            track = DigestTrack.None;

            try
            {
                byte[] d = Payload(zdo, out int count);
                if (d == null) return false;
                if ((uint)index >= (uint)count) return false;

                track = DecodeSlot(d, HeaderBytes + index * SlotBytes);
                return true;
            }
            catch (Exception ex)
            {
                ReportOnce("TrackDigest.TryReadSlot", ex);
                track = DigestTrack.None;
                return false;
            }
        }

        /// <summary>
        /// THE ONE TRACK RESOLVER. What does this creature know about this player, right now, using
        /// the best source available on this peer.
        ///
        /// Precedence, and it is a total order:
        ///   1. This peer is simulating the creature (registered, owned, not exempt, SoM
        ///      perceiving) => answer from the LIVE <see cref="TrackTable"/>. Unquantised, current,
        ///      and the same data every SoM patch gates on.
        ///   2. Otherwise => answer from the REPLICATED digest, which is the owning peer's own
        ///      statement, quantised and up to <see cref="MaxStaleSeconds"/> old.
        ///   3. Otherwise => false.
        ///
        /// Rung 2 is not a fallback for a broken rung 1; it is the normal answer on every peer that
        /// does not own the creature, which in a four-player world is most peers for most creatures.
        /// A HUD, a compat probe and a debug overlay must all come through here rather than reading
        /// the registry directly, or a client would show a blank gem for every creature its
        /// neighbour happens to own.
        ///
        /// Never throws. Allocation-free on both rungs.
        /// </summary>
        public static bool TryResolveTrack(Character c, long playerId, out DigestTrack track)
        {
            track = DigestTrack.None;
            if (playerId == 0L) return false;

            // Unity's overloaded ==, deliberately: it reports a destroyed Character as null while
            // `is null` and ReferenceEquals would march on into a corpse.
            if (c == null) return false;

            try
            {
                // ---- rung 1: live simulation state -------------------------------------
                if (Runtime.Perceiving &&
                    CreatureRegistry.TryGet(c, out CreatureState st) &&
                    st != null && st.Drivable &&
                    st.Tracks.TryGet(playerId, out int slot))
                {
                    ref Track t = ref st.Tracks.At(slot);

                    track.PlayerId = t.PlayerId;
                    track.Detection = t.Detection;
                    track.State = t.State;
                    track.CanSee = t.CanSee;
                    track.CanHear = t.CanHear;
                    track.HadLos = t.HadLos;
                    track.HasEverSeen = t.HasEverSeen;
                    track.TimeSinceSeen = t.TimeSinceSeen;
                    track.Valid = true;
                    return true;
                }

                // ---- rung 2: the replicated digest -------------------------------------
                return TryReadTrack(ZdoOf(c), playerId, out track);
            }
            catch (Exception ex)
            {
                ReportOnce("TrackDigest.TryResolveTrack", ex);
                track = DigestTrack.None;
                return false;
            }
        }

        /// <summary>
        /// The creature-level summary from the best source available: the highest detection across
        /// all tracked players and the highest rung. Both are -1 / <c>Unaware</c> when SoM has
        /// nothing to say. Same precedence as <see cref="TryResolveTrack"/>.
        ///
        /// The highest RUNG is deliberately not derived from the highest-DETECTION row. The ladder
        /// has hysteresis, so a row decaying from 0.45 to 0.35 is still Alerted while a row climbing
        /// to 0.38 has not escalated yet; reading the rung off the best-detection row would drop a
        /// creature out of Alerted at the exact moment a second player closes in.
        /// </summary>
        public static bool TryResolveCreature(Character c, out float detection, out VanillaAlertness state)
        {
            detection = -1f;
            state = VanillaAlertness.Unaware;

            if (c == null) return false;

            try
            {
                if (Runtime.Perceiving &&
                    CreatureRegistry.TryGet(c, out CreatureState st) &&
                    st != null && st.Drivable)
                {
                    TrackTable tracks = st.Tracks;
                    if (tracks.Count == 0)
                    {
                        detection = 0f;
                        state = VanillaAlertness.Unaware;
                        return true;
                    }

                    detection = tracks.TryGetBest(out int best) ? tracks.At(best).Detection : 0f;
                    state = tracks.HighestState();
                    return true;
                }

                ZDO zdo = ZdoOf(c);
                byte[] d = Payload(zdo, out int count);
                if (d == null) return false;

                state = (VanillaAlertness)(d[1] & StateMask);

                float highest = 0f;
                for (int i = 0; i < count; i++)
                {
                    float v = DequantiseDetection(d[HeaderBytes + i * SlotBytes + 8]);
                    if (v > highest) highest = v;
                }

                detection = highest;
                return true;
            }
            catch (Exception ex)
            {
                ReportOnce("TrackDigest.TryResolveCreature", ex);
                detection = -1f;
                state = VanillaAlertness.Unaware;
                return false;
            }
        }

        // =============================================================================
        // DECODE INTERNALS
        // =============================================================================

        /// <summary>
        /// Validates a stored digest and hands back the array and its usable row count, or null.
        ///
        /// THIS IS THE ONLY PLACE A DIGEST IS VALIDATED, and every read above goes through it, so
        /// there is exactly one implementation of "is this array safe to index". The checks, in
        /// order and all of them necessary:
        ///   - a null or short array cannot even carry a header;
        ///   - an unrecognised layout version means the bytes are not ours to interpret;
        ///   - the DECLARED count is clamped to the layout ceiling before it is multiplied, so a
        ///     hostile 255 cannot produce an offset this build never intends to compute;
        ///   - the declared count is then checked AGAINST THE ACTUAL LENGTH, so a truncated array
        ///     yields the rows it really has rather than an index past the end.
        /// The count is clamped down rather than the digest rejected, because a digest written by a
        /// future SoM with extra trailing data is still perfectly readable for the rows it does
        /// carry, and refusing it would make every client blind the moment one peer upgraded.
        /// </summary>
        private static byte[] Payload(ZDO zdo, out int count)
        {
            count = 0;
            if (zdo == null) return null;

            try
            {
                byte[] d = zdo.GetByteArray(SoMKeys.DigestHash);
                if (d == null || d.Length < HeaderBytes) return null;
                if (d[0] != LayoutVersion) return null;

                int declared = d[2];
                if (declared > MaxSlots) declared = MaxSlots;

                int fits = (d.Length - HeaderBytes) / SlotBytes;
                if (declared > fits) declared = fits;
                if (declared < 0) declared = 0;

                count = declared;
                return d;
            }
            catch (Exception ex)
            {
                // Every public read routes through here, so this catch is what makes the whole
                // read side's "never throws" promise true rather than merely intended.
                ReportOnce("TrackDigest.Payload", ex);
                count = 0;
                return null;
            }
        }

        /// <summary>Decodes one slot. The caller has already proved the offset is in range.</summary>
        private static DigestTrack DecodeSlot(byte[] d, int o)
        {
            int flags = d[o + 9];

            DigestTrack t = DigestTrack.None;
            t.PlayerId = ReadInt64(d, o);
            t.Detection = DequantiseDetection(d[o + 8]);
            t.State = (VanillaAlertness)(flags & StateMask);
            t.CanSee = (flags & FlagCanSee) != 0;
            t.CanHear = (flags & FlagCanHear) != 0;
            t.HadLos = (flags & FlagHadLos) != 0;
            t.HasEverSeen = (flags & FlagHasEverSeen) != 0;
            t.TimeSinceSeen = DequantiseAge(d[o + 10]);
            t.Valid = true;
            return t;
        }

        /// <summary>
        /// The creature's ZDO, or null. Reads the publicized <c>Character.m_nview</c> rather than
        /// paying a <c>GetComponent</c> - it is the same object vanilla itself uses everywhere.
        /// </summary>
        private static ZDO ZdoOf(Character c)
        {
            // Unity's overloaded ==, deliberately: it reports a DESTROYED Character as null, while
            // `is null` and ReferenceEquals both bypass it and would march on into a corpse.
            if (c == null) return null;

            try
            {
                ZNetView nview = c.m_nview;
                if (nview == null || !nview.IsValid()) return null;
                return nview.GetZDO();
            }
            catch (Exception ex)
            {
                ReportOnce("TrackDigest.ZdoOf", ex);
                return null;
            }
        }

        // =============================================================================
        // DIAGNOSTICS
        // =============================================================================

        /// <summary>
        /// Renders a stored digest as one stable, parseable line. Allocates; diagnostics only.
        ///
        /// It decodes the digest through the same <see cref="Payload"/> validation every read uses,
        /// so it can never report a digest as healthy that a reader would reject - a self-description
        /// produced by a second implementation is worse than none.
        /// </summary>
        public static string Describe(ZDO zdo)
        {
            try
            {
                if (zdo == null) return "digest=nozdo";

                byte[] raw = zdo.GetByteArray(SoMKeys.DigestHash);
                if (raw == null) return "digest=absent;ack=" + ReadAck(zdo);

                byte[] d = Payload(zdo, out int count);
                if (d == null)
                    return "digest=malformed;bytes=" + raw.Length +
                           ";ver=" + (raw.Length > 0 ? raw[0].ToString() : "?") +
                           ";ack=" + ReadAck(zdo);

                var sb = new System.Text.StringBuilder(64 + count * 40);
                sb.Append("digest=ok;ver=").Append(LayoutVersion)
                  .Append(";bytes=").Append(d.Length)
                  .Append(";rows=").Append(count)
                  .Append(";brain=").Append((d[1] & FlagBrainOff) != 0 ? "off" : "on")
                  .Append(";rung=").Append((VanillaAlertness)(d[1] & StateMask))
                  .Append(";ack=").Append(ReadAck(zdo));

                var ci = System.Globalization.CultureInfo.InvariantCulture;
                for (int i = 0; i < count; i++)
                {
                    DigestTrack t = DecodeSlot(d, HeaderBytes + i * SlotBytes);
                    sb.Append(";[").Append(t.PlayerId)
                      .Append(' ').Append(t.Detection.ToString("0.00", ci))
                      .Append(' ').Append(t.State)
                      .Append(t.CanSee ? " see" : "")
                      .Append(t.CanHear ? " hear" : "")
                      .Append(t.HadLos ? " los" : "")
                      .Append(' ')
                      .Append(t.HasEverSeen ? t.TimeSinceSeen.ToString("0.0", ci) + "s" : "never")
                      .Append(']');
                }

                return sb.ToString();
            }
            catch (Exception ex)
            {
                ReportOnce("TrackDigest.Describe", ex);
                return "digest=error";
            }
        }

        // One error line per site, then silence for the session. Publish runs for every owned
        // creature on every evaluation; an unthrottled log from a failing encode would be tens of
        // thousands of lines a minute and would bury the one stack trace worth reading.
        //
        // Runtime.Guard is deliberately not used: it takes a delegate, so every call would capture a
        // closure - a heap allocation on a path whose stated budget is zero steady-state allocation.
        private static readonly System.Collections.Generic.HashSet<string> _reported =
            new System.Collections.Generic.HashSet<string>();

        private static void ReportOnce(string site, Exception ex)
        {
            if (!_reported.Add(site)) return;

            ShadowsOfMidgard.Log?.LogError(
                $"[SoM/Net] {site} threw (further occurrences suppressed). Replicated track state may be " +
                $"stale or absent for remote peers; SoM's own simulation is unaffected: {ex}");
        }
    }
}
