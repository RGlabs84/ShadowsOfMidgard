using System.Collections.Generic;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// The handful of reference types the per-frame path cannot avoid, recycled instead of
    /// reallocated. Deliberately dull: a free list, a cap, and a clear on return. There is no
    /// generation counter, no rent/return balance tracking and no automatic scope disposal,
    /// because a pool that is harder to reason about than the allocations it replaces is a net
    /// loss and this one exists purely to keep SoM off the Gen0 treadmill.
    ///
    /// WHY IT IS NEEDED AT ALL. The v1 measurement (survey §4) put SoM at roughly 1.1 MB/s of
    /// managed garbage - about one Gen0 collection per second attributable to the mod alone - of
    /// which the non-string remainder was per-frame <c>List</c>s and allocating
    /// <c>Physics.OverlapSphere</c> calls. v2's budget is zero steady-state allocation, and that
    /// is only reachable if the scratch buffers outlive the frame.
    ///
    /// SCOPE - CROSS-CUTTING RULE 10. Everything here is SoM-internal, single-threaded, main-thread
    /// only. Nothing rented from this file may be handed to an external caller: a shared mutable
    /// buffer escaping into another mod is a use-after-return waiting to happen, and the rule is
    /// that a compat call which cannot be answered returns a freshly defaulted instance instead.
    /// There is no locking; calling any of this off the main thread will corrupt a free list.
    ///
    /// RETURNS TAKE <c>ref</c> so the caller's own variable is nulled out. Use-after-return is the
    /// classic pooling bug and it is completely silent - two call sites end up writing into the
    /// same buffer and the symptom shows up somewhere else entirely.
    /// </summary>
    public static class Pools
    {
        // =============================================================================
        // List<T> SCRATCH BUFFERS
        // =============================================================================

        /// <summary>
        /// Pooled <c>List&lt;T&gt;</c> scratch, one free list per element type.
        ///
        /// There is no teardown hook and none is needed: <see cref="Return"/> clears the list
        /// before parking it, so a parked list pins nothing but its own backing array, and the
        /// number of parked lists is capped. That is also why <see cref="Return"/> clearing is not
        /// optional - a retained <c>List&lt;Character&gt;</c> full of destroyed Unity wrappers is
        /// exactly the leak shape survey §4.7 found in v1's dictionaries.
        /// </summary>
        public static class ListPool<T>
        {
            // Small on purpose. More than a handful of simultaneously rented scratch lists means
            // something is holding one across frames, which the cap turns into a visible
            // allocation rather than an invisible leak.
            private const int MaxRetained = 8;

            private static readonly List<List<T>> _free = new List<List<T>>(MaxRetained);
            private static bool _warnedDoubleReturn;

            /// <summary>An empty list. Return it in the same frame you rented it.</summary>
            public static List<T> Rent()
            {
                int last = _free.Count - 1;
                if (last < 0) return new List<T>();

                List<T> list = _free[last];
                _free.RemoveAt(last);
                list.Clear();
                return list;
            }

            /// <summary>
            /// Parks a list and nulls the caller's reference. Over-cap lists are dropped on the
            /// floor for the GC rather than retained, so a one-off spike does not become the
            /// permanent high-water mark.
            /// </summary>
            public static void Return(ref List<T> list)
            {
                if (list == null) return;

                List<T> incoming = list;
                list = null;
                incoming.Clear();

                // A double return puts the same instance in the free list twice, after which two
                // rents hand out one buffer and the two call sites quietly overwrite each other.
                // The free list is tiny, so scanning it is cheaper than the debugging session.
                for (int i = 0; i < _free.Count; i++)
                {
                    if (ReferenceEquals(_free[i], incoming))
                    {
                        if (!_warnedDoubleReturn)
                        {
                            _warnedDoubleReturn = true;
                            ShadowsOfMidgard.Log?.LogError(
                                $"[SoM] Pools.ListPool<{typeof(T).Name}>: the same list was returned twice. Ignoring the second return; fix the call site.");
                        }

                        return;
                    }
                }

                if (_free.Count < MaxRetained) _free.Add(incoming);
            }
        }

        // =============================================================================
        // Collider[] BUFFERS FOR OverlapSphereNonAlloc
        // =============================================================================

        /// <summary>
        /// Size of every pooled collider buffer.
        ///
        /// WHY 128 AND NOT 30. v1 used a <c>Collider[30]</c> for its ally sweep
        /// (<c>CoroutineManager.cs:90</c>). <c>Physics.OverlapSphereNonAlloc</c> fills the buffer
        /// and returns the number written, capping silently at the buffer length - there is no
        /// overflow signal. So the ally count saturated at 30 and under-reported in exactly the
        /// dense raid the group logic exists to handle. 128 covers the measured 50-200 collider
        /// range at 30 m; callers must still compare the returned count against this constant and
        /// treat equality as "the answer is a lower bound", because the truncation is real, not
        /// theoretical.
        /// </summary>
        public const int ColliderBufferSize = 128;

        private const int MaxRetainedColliderBuffers = 4;

        private static readonly List<Collider[]> _colliderFree =
            new List<Collider[]>(MaxRetainedColliderBuffers);

        private static bool _warnedColliderDoubleReturn;

        /// <summary>
        /// A <see cref="ColliderBufferSize"/>-element buffer whose contents are undefined - read
        /// only the first <c>n</c> entries that the physics query reports having written.
        /// </summary>
        public static Collider[] RentColliders()
        {
            int last = _colliderFree.Count - 1;
            if (last < 0) return new Collider[ColliderBufferSize];

            Collider[] buffer = _colliderFree[last];
            _colliderFree.RemoveAt(last);
            return buffer;
        }

        /// <summary>
        /// Parks a collider buffer and nulls the caller's reference.
        ///
        /// The buffer is wiped first, and that is not hygiene theatre: a <c>Collider</c> left in a
        /// parked array is a live managed reference to a Unity wrapper whose GameObject may be
        /// destroyed a second later. Holding it keeps the wrapper alive for the lifetime of the
        /// pool, which is the lifetime of the process.
        /// </summary>
        public static void ReturnColliders(ref Collider[] buffer)
        {
            if (buffer == null) return;

            Collider[] incoming = buffer;
            buffer = null;
            System.Array.Clear(incoming, 0, incoming.Length);

            for (int i = 0; i < _colliderFree.Count; i++)
            {
                if (ReferenceEquals(_colliderFree[i], incoming))
                {
                    if (!_warnedColliderDoubleReturn)
                    {
                        _warnedColliderDoubleReturn = true;
                        ShadowsOfMidgard.Log?.LogError(
                            "[SoM] Pools.ReturnColliders: the same buffer was returned twice. Ignoring the second return; fix the call site.");
                    }

                    return;
                }
            }

            // A buffer of the wrong length is not one of ours (or ColliderBufferSize changed
            // across a reload); let it go rather than hand a short buffer to a caller that will
            // assume the constant.
            if (incoming.Length == ColliderBufferSize && _colliderFree.Count < MaxRetainedColliderBuffers)
                _colliderFree.Add(incoming);
        }

        // =============================================================================
        // TrackTable INSTANCES
        // =============================================================================

        // Sized against the creature registry rather than against a frame: creature churn is
        // steady - things die, things spawn, zones load - so the tables in flight at any moment
        // are on the order of the loaded creature count, not of the working set of one pass.
        private const int MaxRetainedTables = 64;

        private static readonly List<TrackTable> _tableFree = new List<TrackTable>(MaxRetainedTables);
        private static bool _warnedTableDoubleReturn;

        /// <summary>
        /// A cleared <see cref="TrackTable"/> sized to the current
        /// <see cref="TrackTable.ConfiguredCapacity"/>.
        ///
        /// Recycling these matters because creature turnover is continuous and a <c>Track[]</c> is
        /// the one genuinely chunky allocation in the per-creature record. Going through
        /// <c>ResetTo</c> rather than <c>Clear</c> is what makes a config change to the player cap
        /// reach recycled tables and not only freshly allocated ones.
        /// </summary>
        public static TrackTable RentTrackTable()
        {
            int last = _tableFree.Count - 1;
            if (last < 0) return new TrackTable(TrackTable.ConfiguredCapacity);

            TrackTable table = _tableFree[last];
            _tableFree.RemoveAt(last);
            table.ResetTo(TrackTable.ConfiguredCapacity);
            return table;
        }

        /// <summary>
        /// Parks a table and nulls the caller's reference. Cleared on the way in, not on the way
        /// out, so a returned table never sits in the pool still holding one creature's opinion of
        /// a real player.
        /// </summary>
        public static void ReturnTrackTable(ref TrackTable table)
        {
            if (table == null) return;

            TrackTable incoming = table;
            table = null;
            incoming.Clear();

            for (int i = 0; i < _tableFree.Count; i++)
            {
                if (ReferenceEquals(_tableFree[i], incoming))
                {
                    if (!_warnedTableDoubleReturn)
                    {
                        _warnedTableDoubleReturn = true;
                        ShadowsOfMidgard.Log?.LogError(
                            "[SoM] Pools.ReturnTrackTable: the same table was returned twice. Ignoring the second return; fix the call site - two creatures now share one table.");
                    }

                    return;
                }
            }

            if (_tableFree.Count < MaxRetainedTables) _tableFree.Add(incoming);
        }

        // =============================================================================
        // TEARDOWN
        // =============================================================================

        /// <summary>
        /// Drops everything parked. Called on plugin teardown and on world unload.
        ///
        /// The collider buffers are the reason this exists: they are the only pooled thing that can
        /// hold a reference to a Unity object, and a static free list survives a world change. The
        /// <see cref="ListPool{T}"/> free lists are intentionally not touched - they are cleared on
        /// return, cannot pin anything, and reaching them from here would need either reflection or
        /// a registration list, which is exactly the cleverness this file is avoiding.
        /// </summary>
        public static void Reset()
        {
            for (int i = 0; i < _colliderFree.Count; i++)
                System.Array.Clear(_colliderFree[i], 0, _colliderFree[i].Length);

            _colliderFree.Clear();
            _tableFree.Clear();

            _warnedColliderDoubleReturn = false;
            _warnedTableDoubleReturn = false;
        }
    }
}
