using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// =====================================================================================
    /// METRICS EXPORT - the aggregating half of the BarrkBOT telemetry export.
    /// =====================================================================================
    ///
    /// Runs ONLY on the peer ZNet calls the server (a dedicated server, or the host of a local
    /// game). Sweeps every player ZDO for the <see cref="SoMKeys.Metrics"/> blob that
    /// <see cref="StealthMetrics"/> publishes, merges the rows into per-player totals, and writes
    /// <c>BepInEx/config/ShadowsOfMidgard/barrkbot_stealth.json</c> for BarrkBOT's scanner.
    ///
    /// THE FILE FORMAT IS AN INTERFACE, NOT INTERNAL STATE. BarrkBOT reads it off the server's
    /// filesystem by filename pattern and by field name. Do not rename the file or a field without
    /// reading <c>BARRKBOT_CONTRACT.md</c> in the repo root - the changelog rule and the
    /// add-don't-rename rule both live there.
    ///
    /// -------------------------------------------------------------------------------------
    /// THE MERGE IS DELTA-BASED, AND WHY IT HAS TO BE
    /// -------------------------------------------------------------------------------------
    /// Each reporter's blob is CUMULATIVE for that client's session. The sweep cannot simply sum
    /// the latest blobs: two sweeps over an unchanged blob would double-count, and one player's
    /// events are reported by MANY peers over time (whichever client owns the observing creature).
    /// So the export keeps, per (reporter, subject), the last snapshot it consumed, and folds only
    /// the positive difference into the totals. A counter that goes DOWN means the reporter's
    /// client session restarted and the counter began again at zero - the whole new value is the
    /// delta then. This is also why the reporter id travels inside the blob rather than being
    /// inferred from the ZDO: the ZDO is respawn-scoped, and a baseline keyed by it would re-add
    /// a player's whole history every time they died.
    ///
    /// -------------------------------------------------------------------------------------
    /// WHAT THE NUMBERS MEAN - encoded in the contract file, repeated here for the next editor
    /// -------------------------------------------------------------------------------------
    ///   - Totals are SINCE THE SERVER SESSION STARTED (session_started_at in the envelope).
    ///     A server restart resets them. Deliberate: continuing totals across restarts means
    ///     parsing our own previous output back in, and a parse defect then silently corrupts
    ///     history forever - the armour store already walked into that hole once (2.0.1).
    ///     BarrkBOT sweeps far more often than the server restarts and can keep history itself.
    ///   - A player appears in "players" only once something about them was recorded. An empty
    ///     map means "nothing recorded yet" and BarrkBOT renders it as exactly that - never
    ///     pre-seed it with zero rows.
    ///   - times_seen / times_heard / alerts_caused / engagements OVERLAP and must never be
    ///     summed with each other. undetected_kills is not a kill count.
    ///
    /// THREADING. Main thread only. File IO is one small WriteAllText a minute at most, on the
    /// server process, which has no frame budget worth protecting from that.
    /// </summary>
    public static class MetricsExport
    {
        // =============================================================================
        // CADENCE AND PATHS
        // =============================================================================

        /// <summary>Seconds between ZDO sweeps. Half the client publish interval would sample
        /// noise; ~1.5x means every publish is consumed within two sweeps.</summary>
        public const float SweepIntervalSeconds = 15f;

        /// <summary>Seconds between file writes when anything changed. Also published in the
        /// envelope as intervals.write_seconds so the reader can judge staleness fairly.</summary>
        public const float WriteIntervalSeconds = 60f;

        /// <summary>The BarrkBOT scanner matches this name (member-facing word: "stealth").
        /// Renaming it silently unplugs the bot - contract file first.</summary>
        public const string FileName = "barrkbot_stealth.json";

        private static string _directory;
        private static string _filePath;

        private static string Directory_ =>
            _directory ??= Path.Combine(BepInEx.Paths.ConfigPath, "ShadowsOfMidgard");

        private static string FilePath => _filePath ??= Path.Combine(Directory_, FileName);

        // =============================================================================
        // STATE - server-session scoped
        // =============================================================================

        /// <summary>One subject's accumulated totals. Doubles for the two continuous quantities:
        /// they accumulate deltas for a whole server session and a float's 7 digits would start
        /// dropping deciseconds within a long week.</summary>
        internal sealed class Totals
        {
            public string Name = "";
            public double SneakTimeSeconds;
            public double SneakDistanceMeters;
            public ulong TimesSeen;
            public ulong TimesHeard;
            public ulong AlertsCaused;
            public ulong Engagements;
            public ulong UndetectedKills;
        }

        private static readonly Dictionary<long, Totals> _totals = new Dictionary<long, Totals>();
        private static readonly List<long> _order = new List<long>();

        // Last consumed snapshot per (reporter, subject). The inner dictionary is tiny (MaxRows).
        private static readonly Dictionary<long, Dictionary<long, MetricsRowSnapshot>> _baselines =
            new Dictionary<long, Dictionary<long, MetricsRowSnapshot>>();

        // Decode target, reused every sweep. Never escapes this class.
        private static readonly MetricsRowSnapshot[] _decodeRows =
            new MetricsRowSnapshot[StealthMetrics.MaxRows];

        private static float _lastSweepTime = float.NegativeInfinity;
        private static float _lastWriteTime = float.NegativeInfinity;
        private static bool _dirty;
        private static bool _everWrote;
        private static string _sessionStartedAtUtc;
        private static bool _reportedWriteFailure;

        private static bool Enabled =>
            SOMConfig.TelemetryExport == null || SOMConfig.TelemetryExport.Value;

        // =============================================================================
        // ENTRY POINT - one call per Scheduler tick
        // =============================================================================

        public static void Tick(float now)
        {
            if (!Enabled) return;

            ZNet net = ZNet.instance;
            if (net == null || !net.IsServer()) return;

            _sessionStartedAtUtc ??= UtcStamp();

            if (now - _lastSweepTime >= SweepIntervalSeconds)
            {
                _lastSweepTime = now;
                Sweep(net);
            }

            // The first write goes out even with nothing recorded: an envelope with an empty map
            // is the honest "nothing recorded yet", and it is also what makes a freshly deployed
            // export visible to the scanner before anybody sneaks.
            if ((_dirty || !_everWrote) && now - _lastWriteTime >= WriteIntervalSeconds)
            {
                _lastWriteTime = now;
                Write();
            }
        }

        // =============================================================================
        // THE SWEEP
        // =============================================================================

        private static void Sweep(ZNet net)
        {
            // Remote peers: their character ZDO carries the blob their client published.
            List<ZNetPeer> peers = net.GetPeers();
            if (peers != null)
            {
                for (int i = 0; i < peers.Count; i++)
                {
                    ZNetPeer peer = peers[i];
                    if (peer == null || peer.m_characterID == ZDOID.None) continue;

                    ZDO zdo = ZDOMan.instance?.GetZDO(peer.m_characterID);
                    if (zdo == null) continue;

                    Consume(zdo.GetByteArray(SoMKeys.MetricsHash), peer.m_playerName);
                }
            }

            // The host's own player is not a peer; read its ZDO directly. On a dedicated server
            // there is no local player and this is a null test.
            Player local = Player.m_localPlayer;
            ZNetView view = local != null ? local.m_nview : null;
            if (view != null && view.IsValid())
                Consume(view.GetZDO().GetByteArray(SoMKeys.MetricsHash), local.GetPlayerName());
        }

        /// <summary>
        /// Folds one reporter's blob into the totals. <paramref name="reporterName"/> is the name
        /// of the peer the blob came from - it names ONLY the reporter's own row (subject ==
        /// reporter), because that is the one identity the connection actually vouches for.
        /// </summary>
        private static void Consume(byte[] raw, string reporterName)
        {
            int count = StealthMetrics.Decode(raw, _decodeRows, out long reporterId);
            if (count <= 0) return; // absent, stale layout, or garbage - all read as "no report".

            if (!_baselines.TryGetValue(reporterId, out var baseline))
            {
                baseline = new Dictionary<long, MetricsRowSnapshot>();
                _baselines.Add(reporterId, baseline);
            }

            for (int i = 0; i < count; i++)
            {
                ref MetricsRowSnapshot row = ref _decodeRows[i];
                if (row.SubjectId == 0L) continue;

                baseline.TryGetValue(row.SubjectId, out MetricsRowSnapshot last);

                ulong dTime = Delta(row.SneakTimeDs, last.SneakTimeDs);
                ulong dDist = Delta(row.SneakDistanceDm, last.SneakDistanceDm);
                ulong dSeen = Delta(row.TimesSeen, last.TimesSeen);
                ulong dHeard = Delta(row.TimesHeard, last.TimesHeard);
                ulong dAlert = Delta(row.AlertsCaused, last.AlertsCaused);
                ulong dEngage = Delta(row.Engagements, last.Engagements);
                ulong dKills = Delta(row.UndetectedKills, last.UndetectedKills);

                baseline[row.SubjectId] = row;

                bool anything = (dTime | dDist | dSeen | dHeard | dAlert | dEngage | dKills) != 0UL;
                bool named = row.SubjectId == reporterId && !string.IsNullOrEmpty(reporterName);

                // The zero-vs-absent rule: a subject nobody has recorded anything about must not
                // gain a row just because a reporter mentioned them with all-zero deltas.
                if (!_totals.TryGetValue(row.SubjectId, out Totals t))
                {
                    if (!anything) continue;
                    t = new Totals();
                    _totals.Add(row.SubjectId, t);
                    _order.Add(row.SubjectId);
                }

                if (named && t.Name != reporterName)
                {
                    t.Name = reporterName;
                    _dirty = true;
                }

                if (!anything) continue;

                t.SneakTimeSeconds += dTime * 0.1;
                t.SneakDistanceMeters += dDist * 0.1;
                t.TimesSeen += dSeen;
                t.TimesHeard += dHeard;
                t.AlertsCaused += dAlert;
                t.Engagements += dEngage;
                t.UndetectedKills += dKills;
                _dirty = true;
            }
        }

        /// <summary>Positive movement since the last consumed snapshot. A value below its
        /// baseline means the reporter's counters restarted; the whole new value is the delta.</summary>
        private static ulong Delta(uint current, uint last) =>
            current >= last ? current - last : current;

        // =============================================================================
        // THE FILE
        // =============================================================================

        private static void Write()
        {
            try
            {
                System.IO.Directory.CreateDirectory(Directory_);

                string json = ComposeJson(UtcStamp(), _sessionStartedAtUtc, _order, _totals);

                // Temp-then-rename in the same directory, per the BarrkBOT contract: a torn write
                // that happens to parse would be served as truth, and that is the failure mode
                // this dance exists to remove. File.Replace where the target exists (atomic on
                // the same volume), plain move for the very first write.
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, json);

                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                else File.Move(tmp, FilePath);

                _dirty = false;
                _everWrote = true;
            }
            catch (Exception ex)
            {
                // Once per session, not per minute: a full disk or a permissions problem repeats
                // forever and would bury the log. _dirty stays true so a recovered disk gets the
                // next interval's write.
                if (!_reportedWriteFailure)
                {
                    _reportedWriteFailure = true;
                    ShadowsOfMidgard.Log?.LogWarning(
                        $"[SoM/Metrics] could not write '{FilePath}' ({ex.GetType().Name}: {ex.Message}). " +
                        "Further failures this session are not reported; the write is retried every " +
                        $"{WriteIntervalSeconds:F0}s.");
                }
            }
        }

        /// <summary>
        /// Composes the whole file. Pure - no Unity, no clock, no filesystem - so the exact
        /// serializer can be exercised in a standalone harness against the BarrkBOT reader, which
        /// is how the field shapes were validated before shipping. InvariantCulture everywhere: a
        /// server in a comma-decimal locale must not write <c>"3,5"</c>.
        /// </summary>
        internal static string ComposeJson(string generatedAtUtc, string sessionStartedAtUtc,
                                           List<long> order, Dictionary<long, Totals> totals)
        {
            var sb = new StringBuilder(512 + order.Count * 320);

            sb.Append("{\n");
            sb.Append("    \"generated_at\": \"").Append(generatedAtUtc).Append("\",\n");
            sb.Append("    \"source\": \"").Append(ShadowsOfMidgard.ModName).Append(' ')
              .Append(ShadowsOfMidgard.ModVersion).Append("\",\n");
            sb.Append("    \"schema_version\": 1,\n");
            sb.Append("    \"intervals\": { \"write_seconds\": ")
              .Append(((int)WriteIntervalSeconds).ToString(CultureInfo.InvariantCulture))
              .Append(" },\n");
            sb.Append("    \"session_started_at\": \"").Append(sessionStartedAtUtc).Append("\",\n");
            sb.Append("    \"counter_notes\": \"totals are since session_started_at; times_seen, ")
              .Append("times_heard, alerts_caused and engagements overlap and must not be summed; ")
              .Append("undetected_kills is not a kill count\",\n");
            sb.Append("    \"players\": {");

            for (int i = 0; i < order.Count; i++)
            {
                long id = order[i];
                Totals t = totals[id];

                sb.Append(i == 0 ? "\n" : ",\n");
                sb.Append("        \"").Append(id.ToString(CultureInfo.InvariantCulture)).Append("\": {\n");
                sb.Append("            \"name\": \"").Append(EscapeJson(t.Name)).Append("\",\n");
                sb.Append("            \"sneak_time_seconds\": ")
                  .Append(t.SneakTimeSeconds.ToString("F1", CultureInfo.InvariantCulture)).Append(",\n");
                sb.Append("            \"sneak_distance_meters\": ")
                  .Append(t.SneakDistanceMeters.ToString("F1", CultureInfo.InvariantCulture)).Append(",\n");
                sb.Append("            \"times_seen\": ").Append(t.TimesSeen).Append(",\n");
                sb.Append("            \"times_heard\": ").Append(t.TimesHeard).Append(",\n");
                sb.Append("            \"alerts_caused\": ").Append(t.AlertsCaused).Append(",\n");
                sb.Append("            \"engagements\": ").Append(t.Engagements).Append(",\n");
                sb.Append("            \"undetected_kills\": ").Append(t.UndetectedKills).Append("\n");
                sb.Append("        }");
            }

            sb.Append(order.Count == 0 ? "}\n" : "\n    }\n");
            sb.Append("}\n");

            return sb.ToString();
        }

        /// <summary>Minimal JSON string escaping for the one free-text field (a player name).</summary>
        private static string EscapeJson(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";

            StringBuilder sb = null;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool needsEscape = c == '"' || c == '\\' || c < ' ';
                if (sb == null)
                {
                    if (!needsEscape) continue;
                    sb = new StringBuilder(value.Length + 8);
                    sb.Append(value, 0, i);
                }

                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(c);
            }

            return sb?.ToString() ?? value;
        }

        private static string UtcStamp() =>
            DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        // =============================================================================
        // TEARDOWN
        // =============================================================================

        /// <summary>
        /// World-scoped teardown, from <see cref="Scheduler.Shutdown"/>. Flushes a final write so
        /// a clean shutdown never discards up to a minute of recorded play, then drops everything;
        /// the next world is a new session with a new session_started_at.
        /// </summary>
        public static void Clear()
        {
            if (_dirty && _sessionStartedAtUtc != null) Write();

            _totals.Clear();
            _order.Clear();
            _baselines.Clear();
            _lastSweepTime = float.NegativeInfinity;
            _lastWriteTime = float.NegativeInfinity;
            _dirty = false;
            _everWrote = false;
            _sessionStartedAtUtc = null;
            _reportedWriteFailure = false;
        }
    }
}
