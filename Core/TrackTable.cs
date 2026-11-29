using System;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Every <see cref="Track"/> belonging to ONE creature - its memory of each player it is
    /// currently keeping tabs on. One of these hangs off each CreatureState.
    ///
    /// SHAPE. A densely packed <c>Track[]</c> plus a count. Slots <c>[0, Count)</c> are always
    /// occupied, so there is no per-slot InUse flag and no hole-skipping in the iteration; a
    /// consumer walks <c>for (int i = 0; i &lt; t.Count; i++) { ref Track trk = ref t.At(i); }</c>
    /// and that is the whole contract. Deliberately NOT an <c>IEnumerable</c>: a foreach over an
    /// interface boxes the enumerator, and a <c>yield return</c> iterator allocates a state
    /// machine, on a path that runs for every creature every frame.
    ///
    /// LOOKUP IS A LINEAR SCAN, ON PURPOSE. The table holds at most a handful of entries -
    /// ten by default - so finding a player is ten <c>long</c> compares over one contiguous cache
    /// line's worth of memory. A <c>Dictionary</c> would be slower here and would add a hash and a
    /// bucket chase to a path the sense patches hit at 20 Hz per creature (facts §2.8).
    ///
    /// SLOT INDICES ARE NOT HANDLES. Any structural change - GetOrAdd, Remove, PruneStale, Clear -
    /// may renumber the slots. Never store a slot index past the loop that obtained it, and never
    /// put one on a queue that survives a frame; that is precisely the defect the plan calls out
    /// for the deferred-LOS design (WP-6b), which must carry a stable player id instead.
    ///
    /// THREADING. Main thread only. It reads <c>Time.time</c> and is owned by the scheduler.
    /// </summary>
    public sealed class TrackTable
    {
        // -----------------------------------------------------------------------------
        // CAPACITY
        // -----------------------------------------------------------------------------

        /// <summary>Matches SOMConfig's MaxTrackedPlayersPerCreature default.</summary>
        public const int DefaultCapacity = 10;

        /// <summary>One track is the degenerate but legal case: single player, v1 behaviour.</summary>
        public const int MinCapacity = 1;

        /// <summary>
        /// Hard ceiling. Not a taste judgement - the replicated digest (WP-8) encodes the slot
        /// count in a byte and has to fit in a ZDO field that is resent in full on every revision
        /// bump, and the eviction scan is O(capacity) per new player. Somebody setting this to
        /// 500 in a TOML would degrade the whole server, so the config binder clamps here.
        /// </summary>
        public const int MaxCapacity = 32;

        private static int _configuredCapacity = DefaultCapacity;

        /// <summary>
        /// The capacity newly created and newly recycled tables are built at. This is where
        /// SOMConfig's MaxTrackedPlayersPerCreature lands.
        ///
        /// It is a pushed value rather than a direct read of the config so that this file has no
        /// compile-time dependency on the config layer, and so that a table can be constructed
        /// before the config exists (the registry can outlive a config reload; a null config must
        /// never mean "capacity zero", which would make every creature blind).
        /// </summary>
        public static int ConfiguredCapacity => _configuredCapacity;

        /// <summary>
        /// Called by the config binder on bind and on every synced change. Clamped rather than
        /// rejected: a hostile or fat-fingered value must degrade to something workable, never to
        /// zero tracks, because zero tracks means SoM answers "cannot sense" for everyone and that
        /// is more stealth than the mod is allowed to grant (rule 8 in the other direction - the
        /// floor is vanilla, and a mod that blinds every creature is not a floor, it is a cheat).
        ///
        /// Existing tables keep the capacity they were built with; the new value applies to tables
        /// created or recycled after this call. Resizing 200 live tables mid-session to honour a
        /// slider is churn for no benefit, and shrinking one would have to choose whom to evict.
        /// </summary>
        public static void SetConfiguredCapacity(int players)
        {
            int clamped = Mathf.Clamp(players, MinCapacity, MaxCapacity);
            if (clamped != players)
                ShadowsOfMidgard.Log?.LogWarning(
                    $"[SoM] MaxTrackedPlayersPerCreature {players} is outside [{MinCapacity}, {MaxCapacity}]; using {clamped}.");
            _configuredCapacity = clamped;
        }

        // -----------------------------------------------------------------------------
        // STORAGE
        // -----------------------------------------------------------------------------

        private Track[] _tracks;
        private int _count;
        private int _cap;

        public TrackTable() : this(_configuredCapacity) { }

        public TrackTable(int capacity)
        {
            _cap = Mathf.Clamp(capacity, MinCapacity, MaxCapacity);
            _tracks = new Track[_cap];
            _count = 0;
        }

        /// <summary>Number of occupied slots. Valid slot indices are <c>[0, Count)</c>.</summary>
        public int Count => _count;

        /// <summary>Maximum number of players this table will hold before it evicts.</summary>
        public int Capacity => _cap;

        /// <summary>True when this creature has no memory of anybody.</summary>
        public bool IsEmpty => _count == 0;

        // -----------------------------------------------------------------------------
        // LOOKUP AND ITERATION
        // -----------------------------------------------------------------------------

        /// <summary>
        /// Finds the slot holding <paramref name="playerId"/>. Does not create anything, so this
        /// is what the sense patches use - a patch must be able to say "I have no opinion about
        /// this target" (cross-cutting rule 9) without silently minting a track for every
        /// character vanilla's FindEnemy happens to iterate past.
        /// </summary>
        public bool TryGet(long playerId, out int slot)
        {
            // No early-out on playerId == 0: an invalid id can never have been stored (GetOrAdd
            // rejects it), so the scan simply fails, which is the right answer.
            for (int i = 0; i < _count; i++)
            {
                if (_tracks[i].PlayerId == playerId)
                {
                    slot = i;
                    return true;
                }
            }

            slot = -1;
            return false;
        }

        /// <summary>
        /// The track at <paramref name="slot"/>, by reference so the caller can write to it.
        /// Always take the result as <c>ref Track</c>; taking it by value gets you a copy and your
        /// writes go nowhere.
        /// </summary>
        public ref Track At(int slot)
        {
            // Cannot return a null ref, and returning a shared dummy would let a bug write into a
            // slot that is silently discarded. An out-of-range slot is a caller defect; every patch
            // body is Runtime.Guard-wrapped, so throwing is reported once and contained.
            if ((uint)slot >= (uint)_count)
                throw new ArgumentOutOfRangeException(
                    nameof(slot), slot, $"TrackTable has {_count} occupied slots.");

            return ref _tracks[slot];
        }

        // -----------------------------------------------------------------------------
        // INSERTION AND EVICTION
        // -----------------------------------------------------------------------------

        /// <summary>Convenience overload stamping <c>Time.time</c>; see the primary overload.</summary>
        public ref Track GetOrAdd(long playerId) => ref GetOrAdd(playerId, Time.time);

        /// <summary>
        /// Returns the track for <paramref name="playerId"/>, creating it if the creature has not
        /// met this player before. <paramref name="now"/> is threaded in rather than read from
        /// <c>Time.time</c> so the scheduler - which already holds the frame's timestamp in a
        /// local - is not billed a native property call per creature per player.
        ///
        /// EVICTION POLICY: OLDEST <see cref="Track.LastEvalTime"/> WINS. This is the trap in the
        /// whole package and it is worth being explicit about.
        ///
        /// The obvious policy is to evict the lowest-detection track, on the reasoning that it is
        /// the least interesting. It is exactly backwards. The lowest-detection track belongs to
        /// the best-hidden player - the one the entire mod exists to serve. Evicting them resets
        /// their detection to zero and, worse, hands them a *fresh* track the moment they are
        /// looked at again, so a player who has spent two minutes carefully staying at 0.05
        /// detection is indistinguishable from one who just walked in. The player being punished
        /// for playing well would never see why.
        ///
        /// Staleness is the honest measure of "SoM is not currently modelling this pair anyway":
        /// the scheduler stamps LastEvalTime every time it evaluates, so the oldest stamp is the
        /// player who is furthest away, out of range, logged out, or otherwise already outside the
        /// simulated set. It is also self-correcting for the local player - if they are close
        /// enough to matter they are being evaluated, so their stamp is fresh and they cannot be
        /// evicted by a crowd of remote players.
        ///
        /// Throws on a zero id. <c>Player.GetPlayerID()</c> returns 0 for an invalid ZNetView, and
        /// a zero-keyed track would be silently shared by every player whose character had not
        /// finished spawning - one player's detection level applied to all of them. Callers filter
        /// invalid ids; there is no sensible track to return here.
        /// </summary>
        public ref Track GetOrAdd(long playerId, float now)
        {
            if (playerId == 0L)
                throw new ArgumentException(
                    "playerId 0 is not a player identity - Player.GetPlayerID() returns 0 for an invalid ZNetView. Filter it before calling.",
                    nameof(playerId));

            for (int i = 0; i < _count; i++)
            {
                if (_tracks[i].PlayerId == playerId)
                    return ref _tracks[i];
            }

            if (_count < _cap)
            {
                int slot = _count++;
                _tracks[slot].Reset(playerId, now);
                return ref _tracks[slot];
            }

            // Full: overwrite the stalest slot in place. In place, rather than remove-then-append,
            // so the surviving tracks keep their slot numbers and the replicated digest keeps its
            // byte layout - a reshuffle would change the digest for tracks that did not change,
            // and the digest is gated on real change to keep ZDO churn down (WP-8).
            int stalest = 0;
            float oldest = _tracks[0].LastEvalTime;
            for (int i = 1; i < _count; i++)
            {
                if (_tracks[i].LastEvalTime < oldest)
                {
                    oldest = _tracks[i].LastEvalTime;
                    stalest = i;
                }
            }

            _tracks[stalest].Reset(playerId, now);
            return ref _tracks[stalest];
        }

        // -----------------------------------------------------------------------------
        // REMOVAL
        // -----------------------------------------------------------------------------

        /// <summary>Forgets this player entirely. Returns false if there was nothing to forget.</summary>
        public bool Remove(long playerId)
        {
            for (int i = 0; i < _count; i++)
            {
                if (_tracks[i].PlayerId == playerId)
                {
                    RemoveAt(i);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Drops every track the scheduler has not touched for <paramref name="maxAge"/> seconds
        /// and returns how many went. Without this the only reclaim path is eviction pressure, so
        /// a creature that once met ten players would hold all ten forever - including players who
        /// logged out an hour ago - and the newest arrival would immediately evict somebody.
        ///
        /// Iterates backwards because <see cref="RemoveAt"/> shifts the tail down; walking forward
        /// and removing would skip the element that slid into the vacated slot.
        /// </summary>
        public int PruneStale(float now, float maxAge)
        {
            int removed = 0;
            for (int i = _count - 1; i >= 0; i--)
            {
                if (now - _tracks[i].LastEvalTime > maxAge)
                {
                    RemoveAt(i);
                    removed++;
                }
            }

            return removed;
        }

        /// <summary>Forgets everybody. Used when a creature dies, unloads, or is recycled through the pool.</summary>
        public void Clear()
        {
            // Track holds no reference-typed fields, so this is not about letting the GC collect
            // anything - it is so that a slot resurrected by a bug reads as zeroed rather than as
            // the previous creature's opinion of a real player.
            if (_count > 0) Array.Clear(_tracks, 0, _count);
            _count = 0;
        }

        /// <summary>
        /// Clears the table and re-arms it at <paramref name="capacity"/>. The recycle path:
        /// <see cref="Pools"/> calls this when handing a table to a new creature so that a config
        /// change to the player cap reaches recycled tables and not just freshly allocated ones.
        ///
        /// The backing array is only ever grown, never shrunk - releasing a 10-element struct array
        /// to reallocate a 6-element one produces garbage to save 250 bytes.
        /// </summary>
        public void ResetTo(int capacity)
        {
            Clear();
            _cap = Mathf.Clamp(capacity, MinCapacity, MaxCapacity);
            if (_tracks.Length < _cap) _tracks = new Track[_cap];
        }

        // Ordered removal: shift the tail down by one. Swap-with-last would be O(1) instead of
        // O(n), but n is at most 32 struct copies and a stable order keeps the replicated digest
        // from changing bytes for tracks that did not change.
        private void RemoveAt(int slot)
        {
            int tail = _count - slot - 1;
            if (tail > 0) Array.Copy(_tracks, slot + 1, _tracks, slot, tail);
            _count--;
            _tracks[_count] = default;
        }

        // -----------------------------------------------------------------------------
        // AGGREGATES
        // -----------------------------------------------------------------------------

        /// <summary>
        /// The slot with the highest <see cref="Track.Detection"/> - "who is this creature most
        /// aware of". False when the table is empty.
        ///
        /// THE HUD MUST NOT USE THIS. The stealth gem shows the local player how well *they* are
        /// hidden, so it reads the local player's own track via <see cref="TryGet"/> with
        /// <c>Player.m_localPlayer.GetPlayerID()</c>. Rendering the aggregate would show a
        /// perfectly hidden player a red gem because somebody else across the valley is being
        /// chased - which is v1's bug restated, and it is the single most visible symptom of the
        /// thing this overhaul is fixing.
        ///
        /// The legitimate consumers are the replicated digest's summary and the frozen legacy
        /// <c>AwarenessData</c> projection, which is a one-value-per-creature shape that predates
        /// per-player tracks and cannot represent anything else.
        /// </summary>
        public bool TryGetBest(out int slot)
        {
            if (_count == 0)
            {
                slot = -1;
                return false;
            }

            int best = 0;
            float highest = _tracks[0].Detection;
            for (int i = 1; i < _count; i++)
            {
                if (_tracks[i].Detection > highest)
                {
                    highest = _tracks[i].Detection;
                    best = i;
                }
            }

            slot = best;
            return true;
        }

        /// <summary>
        /// The highest alertness rung across all tracks, or <c>Unaware</c> when empty. This is what
        /// drives the real <c>BaseAI.Alert()</c>/<c>SetAlerted</c> - vanilla's alert flag is per
        /// creature, not per target, so a creature alerted by anybody is alerted.
        ///
        /// It is deliberately NOT derived from <see cref="TryGetBest"/>. The ladder has hysteresis,
        /// so the highest-detection track is not always the highest-state one: a track decaying
        /// from 0.45 to 0.35 is still Alerted, while a track climbing to 0.38 has not yet crossed
        /// the 0.40 escalation threshold. Reading state off the best-detection slot would drop the
        /// creature out of Alerted at the exact moment a second player is closing in.
        /// </summary>
        public VanillaAlertness HighestState()
        {
            VanillaAlertness highest = VanillaAlertness.Unaware;
            for (int i = 0; i < _count; i++)
            {
                if (_tracks[i].State > highest) highest = _tracks[i].State;
            }

            return highest;
        }
    }
}
