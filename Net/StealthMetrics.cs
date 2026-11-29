using System.Collections.Generic;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// One decoded row of a replicated metrics blob: what SOME peer has counted about ONE player.
    /// A struct for the same reason <see cref="DigestTrack"/> is one (cross-cutting rule 10): every
    /// assignment is a copy and no two readers can share a mutable instance.
    /// </summary>
    public struct MetricsRowSnapshot
    {
        /// <summary>The counted player's <c>Player.GetPlayerID()</c>. Never a ZDOID - the same two
        /// reasons as <see cref="TrackDigest"/>, which owns the full argument.</summary>
        public long SubjectId;

        /// <summary>Time spent crouched, in DECISECONDS on the wire (u32, ~13.6 years of ceiling).
        /// Self-reported: only the row where subject == reporter ever carries it.</summary>
        public uint SneakTimeDs;

        /// <summary>Distance covered while crouched, in DECIMETERS on the wire. Self-reported,
        /// like <see cref="SneakTimeDs"/>.</summary>
        public uint SneakDistanceDm;

        /// <summary>Rising edges of a creature's <c>Track.CanSee</c> on this player.</summary>
        public uint TimesSeen;

        /// <summary>Rising edges of a creature's <c>Track.CanHear</c> on this player.</summary>
        public uint TimesHeard;

        /// <summary>Creatures whose alertness about this player crossed INTO Alerted.</summary>
        public uint AlertsCaused;

        /// <summary>Creatures whose alertness about this player crossed INTO Engaged.</summary>
        public uint Engagements;

        /// <summary>Modelled creatures killed by this player while the creature's alertness about
        /// them was still at most Suspicious. NOT a kill count - see the BarrkBOT contract.</summary>
        public uint UndetectedKills;
    }

    /// <summary>
    /// =====================================================================================
    /// STEALTH METRICS - the counting half of the BarrkBOT telemetry export.
    /// =====================================================================================
    ///
    /// Counts stealth events on THE PEER THAT CAN OBSERVE THEM and publishes the counters as one
    /// byte[] field (<see cref="SoMKeys.Metrics"/>) on the local player's own ZDO, where they
    /// replicate to the server for <see cref="MetricsExport"/> to aggregate and write to disk.
    ///
    /// -------------------------------------------------------------------------------------
    /// WHY THE COUNTING CANNOT HAPPEN ON THE SERVER
    /// -------------------------------------------------------------------------------------
    /// Every event below is produced by SoM's own evaluation, and SoM evaluates a creature ONLY on
    /// the peer that owns it - which during play is normally the nearest player's client, not the
    /// dedicated server (the same topology fact BlightedHeart's contract file documents for kill
    /// hooks). Sneak time and distance are worse still: they come off the local player's pose,
    /// which only that player's own client measures. So each peer counts what it alone can see:
    ///
    ///   - the LOCAL PLAYER's sneak time and distance (pose-derived, self-reported), and
    ///   - detection events about ANY player, counted by the peer that owns the observing
    ///     creature. Each creature has exactly one owner, so no event is counted twice.
    ///
    /// The server then merges rows from all reporters per subject. That merge - and every
    /// hostile-input concern about the blob - belongs to <see cref="MetricsExport"/>.
    ///
    /// -------------------------------------------------------------------------------------
    /// WHY A PLAYER-ZDO FIELD AND NOT AN RPC
    /// -------------------------------------------------------------------------------------
    /// The player ZDO's revision already moves every frame the player moves, so one more field
    /// written every <see cref="PublishIntervalSeconds"/> adds no replication traffic that was not
    /// already being paid for - where a custom RPC would be a second wire surface with its own
    /// registration, ordering and version questions. The blob is cumulative for the client
    /// session, so losing an update costs nothing: the next publish carries the same totals.
    ///
    /// THE PLAYER ZDO DIES ON EVERY RESPAWN (Game.SpawnPlayer instantiates a fresh prefab - the
    /// TrackDigest header documents the chapter and verse). The counters therefore live HERE, in
    /// plugin statics, and the publish gate detects the new ZDO by identity and re-stamps it.
    ///
    /// -------------------------------------------------------------------------------------
    /// WIRE LAYOUT - version 1. Read by <see cref="Decode"/>, which assumes hostile input.
    /// -------------------------------------------------------------------------------------
    /// <code>
    ///   byte  0      layout version (LayoutVersion). Unknown version = reject whole blob.
    ///   byte  1      row count, 0..MaxRows.
    ///   bytes 2-9    reporter player id, little-endian int64 - who counted these rows. Carried
    ///                in the blob rather than inferred from the ZDO it sits on, because the ZDO
    ///                is respawn-scoped and the server's delta baselines must survive respawns.
    ///   then `count` slots of RowBytes each, laid out as MetricsRowSnapshot in order:
    ///     bytes 0-7  subject player id, little-endian int64
    ///     then seven little-endian u32 counters.
    /// </code>
    /// Byte order by hand, not BitConverter, for TrackDigest's reasons (endianness + allocation).
    ///
    /// COUNTER SEMANTICS, for anyone reshaping the export: TimesSeen, TimesHeard, AlertsCaused
    /// and Engagements OVERLAP - one approach that gets you seen typically also escalates the
    /// creature, so summing them counts single events several times. They must be presented
    /// individually, never totalled. This is encoded in the BarrkBOT contract file.
    ///
    /// THREADING. Main thread only, like the rest of SoM's shared state.
    /// </summary>
    public static class StealthMetrics
    {
        // =============================================================================
        // LAYOUT
        // =============================================================================

        /// <summary>Wire layout version. A reader that does not recognise it rejects the blob,
        /// which reads as "this peer has reported nothing" - the honest floor.</summary>
        public const byte LayoutVersion = 1;

        /// <summary>Bytes before the first row: version, count, reporter id.</summary>
        public const int HeaderBytes = 10;

        /// <summary>Bytes per row: 8 subject id + 7 x 4 counters.</summary>
        public const int RowBytes = 36;

        /// <summary>
        /// Hard ceiling on subjects one peer reports. Sixteen is over any real concurrent-player
        /// count a creature-owning peer can observe; a seventeenth subject is dropped and logged
        /// once rather than evicting somebody, because a counter that silently restarts is worse
        /// telemetry than one that is missing (the BarrkBOT zero-vs-absent rule).
        /// </summary>
        public const int MaxRows = 16;

        /// <summary>Largest blob this build writes: 586 bytes.</summary>
        public const int MaxBytes = HeaderBytes + MaxRows * RowBytes;

        /// <summary>
        /// Seconds between publishes of a changed blob. Ten seconds against counters whose
        /// consumer renders them at a two-hour sweep cadence: the field stays fresh to the second
        /// sweep while a sneaking player's ZDO takes one extra Set per six hundred frames.
        /// </summary>
        public const float PublishIntervalSeconds = 10f;

        // =============================================================================
        // STATE - client-session scoped, cleared by Clear()
        // =============================================================================

        /// <summary>One player's accumulating counters. A class rather than a struct-in-dictionary
        /// so the hot paths mutate in place; one allocation per subject per session, never per
        /// frame.</summary>
        private sealed class Row
        {
            public float SneakTimeSeconds;
            public float SneakDistanceMeters;
            public uint TimesSeen;
            public uint TimesHeard;
            public uint AlertsCaused;
            public uint Engagements;
            public uint UndetectedKills;
        }

        private static readonly Dictionary<long, Row> _rows = new Dictionary<long, Row>();

        // Insertion order, so the encoded byte stream is deterministic and the publish gate's
        // byte compare never fires on dictionary-order noise.
        private static readonly List<long> _order = new List<long>();

        private static float _lastPublishTime = float.NegativeInfinity;

        // What was last written, and to which ZDO. The array is compared to suppress no-op writes;
        // the ZDO identity detects a respawn (fresh player ZDO) that needs a re-stamp even though
        // the bytes are unchanged.
        private static byte[] _published;
        private static ZDO _publishedZdo;

        private static bool _reportedRowOverflow;

        // Encode scratch. THIS BUFFER MUST NEVER REACH A ZDO - ZDO.Set(int, byte[]) stores the
        // reference (TrackDigest documents the mechanism). Every publish copies to an exact-size
        // fresh array.
        private static readonly byte[] _scratch = new byte[MaxBytes];

        /// <summary>Whether the export is switched on. Null-guarded because the entry is bound in
        /// SOMConfig.Init and a tick can legitimately run before a config file was touched.</summary>
        private static bool Enabled =>
            SOMConfig.TelemetryExport == null || SOMConfig.TelemetryExport.Value;

        // =============================================================================
        // INTAKE - called from the scheduler and the damage hook
        // =============================================================================

        /// <summary>
        /// Per-frame accumulation and the publish gate. Called once per <see cref="Scheduler"/>
        /// tick, outside the Perceiving gate - sneak time is a fact about the player, not an
        /// opinion about a creature, so it keeps accruing while SoM is degraded.
        /// </summary>
        public static void Tick(float now, float dt)
        {
            if (!Enabled) return;

            long localId = PlayerRegistry.LocalPlayerId;
            if (localId == 0L) return; // dedicated server: nothing to self-report, nothing to publish.

            if (PlayerRegistry.TryGet(localId, out PlayerProfile p) && p != null &&
                p.PoseValid && p.IsCrouching && dt > 0f)
            {
                Row self = GetOrAdd(localId);
                if (self != null)
                {
                    self.SneakTimeSeconds += dt;
                    self.SneakDistanceMeters += p.Speed * dt;
                }
            }

            if (now - _lastPublishTime >= PublishIntervalSeconds)
            {
                _lastPublishTime = now;
                Publish(p);
            }
        }

        /// <summary>
        /// Post-evaluation edge detection for one (creature, player) pair. The caller hands the
        /// pair's pre-evaluation sense state; anything that flipped upward this evaluation is an
        /// event. Falling edges are not events - losing a player is the model working, not a fact
        /// about the player worth a counter.
        /// </summary>
        public static void NoteEdges(long subjectId, bool wasSee, bool wasHear,
                                     VanillaAlertness wasState, ref Track trk)
        {
            if (!Enabled || subjectId == 0L) return;

            bool see = !wasSee && trk.CanSee;
            bool hear = !wasHear && trk.CanHear;
            bool alert = wasState < VanillaAlertness.Alerted && trk.State >= VanillaAlertness.Alerted;
            bool engage = wasState < VanillaAlertness.Engaged && trk.State >= VanillaAlertness.Engaged;

            // The common case by an enormous margin: nothing moved. One branch, no lookup.
            if (!see && !hear && !alert && !engage) return;

            Row row = GetOrAdd(subjectId);
            if (row == null) return;

            if (see) row.TimesSeen++;
            if (hear) row.TimesHeard++;
            if (alert) row.AlertsCaused++;
            if (engage) row.Engagements++;
        }

        /// <summary>
        /// One modelled creature died to <paramref name="subjectId"/> without ever confirming
        /// them. Called by <see cref="DamageHook"/> on a killing blow, judged against the track
        /// state BEFORE the hook raises the detection floor - after the raise every kill reads as
        /// detected and the counter could never move.
        /// </summary>
        public static void NoteUndetectedKill(long subjectId)
        {
            if (!Enabled || subjectId == 0L) return;

            Row row = GetOrAdd(subjectId);
            if (row != null) row.UndetectedKills++;
        }

        private static Row GetOrAdd(long subjectId)
        {
            if (_rows.TryGetValue(subjectId, out Row row)) return row;

            if (_rows.Count >= MaxRows)
            {
                if (!_reportedRowOverflow)
                {
                    _reportedRowOverflow = true;
                    ShadowsOfMidgard.Log?.LogWarning(
                        $"[SoM/Metrics] more than {MaxRows} distinct players counted this session; " +
                        "further players are not recorded (existing counters are unaffected).");
                }
                return null;
            }

            row = new Row();
            _rows.Add(subjectId, row);
            _order.Add(subjectId);
            return row;
        }

        // =============================================================================
        // PUBLISH - the only writer of SoM_Metrics
        // =============================================================================

        private static void Publish(PlayerProfile local)
        {
            if (_order.Count == 0) return;

            Player player = local?.Player;
            ZNetView view = player != null ? player.m_nview : null;
            ZDO zdo = view != null && view.IsValid() ? view.GetZDO() : null;
            if (zdo == null) return; // mid-respawn; the next interval finds the new ZDO.

            int length = Encode(local.PlayerId);

            bool sameZdo = ReferenceEquals(zdo, _publishedZdo);
            if (sameZdo && _published != null && SameBytes(_published, _scratch, length)) return;

            byte[] payload = new byte[length];
            System.Array.Copy(_scratch, payload, length);

            zdo.Set(SoMKeys.MetricsHash, payload);
            _published = payload;
            _publishedZdo = zdo;
        }

        private static int Encode(long reporterId)
        {
            _scratch[0] = LayoutVersion;
            _scratch[1] = (byte)_order.Count;
            WriteLong(_scratch, 2, reporterId);

            int offset = HeaderBytes;
            for (int i = 0; i < _order.Count; i++)
            {
                long id = _order[i];
                Row row = _rows[id];

                WriteLong(_scratch, offset, id);
                WriteUInt(_scratch, offset + 8, ToDeci(row.SneakTimeSeconds));
                WriteUInt(_scratch, offset + 12, ToDeci(row.SneakDistanceMeters));
                WriteUInt(_scratch, offset + 16, row.TimesSeen);
                WriteUInt(_scratch, offset + 20, row.TimesHeard);
                WriteUInt(_scratch, offset + 24, row.AlertsCaused);
                WriteUInt(_scratch, offset + 28, row.Engagements);
                WriteUInt(_scratch, offset + 32, row.UndetectedKills);
                offset += RowBytes;
            }

            return offset;
        }

        /// <summary>Tenths, saturating at the u32 ceiling rather than wrapping - a wrapped
        /// cumulative counter reads as a reset and the server would re-add the whole range.</summary>
        private static uint ToDeci(float value)
        {
            float deci = value * 10f;
            if (deci <= 0f) return 0u;
            if (deci >= uint.MaxValue) return uint.MaxValue;
            return (uint)deci;
        }

        private static bool SameBytes(byte[] a, byte[] b, int length)
        {
            if (a.Length != length) return false;
            for (int i = 0; i < length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        private static void WriteLong(byte[] buf, int offset, long value)
        {
            for (int i = 0; i < 8; i++)
                buf[offset + i] = (byte)(value >> (8 * i));
        }

        private static void WriteUInt(byte[] buf, int offset, uint value)
        {
            for (int i = 0; i < 4; i++)
                buf[offset + i] = (byte)(value >> (8 * i));
        }

        // =============================================================================
        // READ SIDE - used by MetricsExport. Assumes hostile input, exactly like TrackDigest:
        // the blob may come from an older SoM, a newer SoM, or a client that is lying.
        // =============================================================================

        /// <summary>
        /// Decodes a blob into <paramref name="rows"/> (caller-owned, at least
        /// <see cref="MaxRows"/> long). Returns the row count, or -1 for anything unreadable.
        /// Never throws, never indexes past a bound it has not checked.
        /// </summary>
        public static int Decode(byte[] raw, MetricsRowSnapshot[] rows, out long reporterId)
        {
            reporterId = 0L;

            if (raw == null || rows == null || raw.Length < HeaderBytes) return -1;
            if (raw[0] != LayoutVersion) return -1;

            int count = raw[1];
            if (count > MaxRows) return -1;
            if (raw.Length != HeaderBytes + count * RowBytes) return -1;

            reporterId = ReadLong(raw, 2);
            if (reporterId == 0L) return -1;

            int offset = HeaderBytes;
            for (int i = 0; i < count; i++)
            {
                rows[i].SubjectId = ReadLong(raw, offset);
                rows[i].SneakTimeDs = ReadUInt(raw, offset + 8);
                rows[i].SneakDistanceDm = ReadUInt(raw, offset + 12);
                rows[i].TimesSeen = ReadUInt(raw, offset + 16);
                rows[i].TimesHeard = ReadUInt(raw, offset + 20);
                rows[i].AlertsCaused = ReadUInt(raw, offset + 24);
                rows[i].Engagements = ReadUInt(raw, offset + 28);
                rows[i].UndetectedKills = ReadUInt(raw, offset + 32);
                offset += RowBytes;
            }

            return count;
        }

        private static long ReadLong(byte[] buf, int offset)
        {
            long value = 0L;
            for (int i = 0; i < 8; i++)
                value |= (long)buf[offset + i] << (8 * i);
            return value;
        }

        private static uint ReadUInt(byte[] buf, int offset)
        {
            uint value = 0u;
            for (int i = 0; i < 4; i++)
                value |= (uint)buf[offset + i] << (8 * i);
            return value;
        }

        // =============================================================================
        // TEARDOWN
        // =============================================================================

        /// <summary>World-scoped teardown, from <see cref="Scheduler.Shutdown"/>. The counters
        /// are client-session-scoped and a world boundary ends the session.</summary>
        public static void Clear()
        {
            _rows.Clear();
            _order.Clear();
            _lastPublishTime = float.NegativeInfinity;
            _published = null;
            _publishedZdo = null;
            _reportedRowOverflow = false;
        }
    }
}
