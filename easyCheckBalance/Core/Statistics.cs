//  ---------------------------------------------------------------------------------
//  Copyright © eDahab. All rights reserved.
//  ---------------------------------------------------------------------------------

using System.Data;
using System.Threading.Channels;
using easyCheckBalance.Models;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace easyCheckBalance.Core
{
    /// <summary>
    /// Collects session records and SMPP connection events. Every record is logged as a structured event
    /// (Seq + file) and queued for <see cref="StatisticsWriter"/>, which writes them to SQL Server in the
    /// background. Recording never blocks or fails a customer request.
    /// </summary>
    public class StatisticsRecorder
    {
        private readonly Channel<SessionRecord> _sessions;
        private readonly Channel<SmppConnectionEvent> _connections;
        private readonly ILogger<StatisticsRecorder> _logger;

        public StatisticsRecorder(IOptions<Config> options, IConfiguration configuration, ILogger<StatisticsRecorder> logger)
        {
            _logger = logger;
            var cfg = options.Value.Statistics ?? new StatisticsConfig();
            DatabaseEnabled = cfg.Enabled && !string.IsNullOrWhiteSpace(configuration.GetConnectionString("UssdDb"));

            // Bounded so a long database outage can't use unlimited memory; oldest records are dropped first.
            _sessions = Channel.CreateBounded<SessionRecord>(new BoundedChannelOptions(200_000)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true
            });
            _connections = Channel.CreateBounded<SmppConnectionEvent>(new BoundedChannelOptions(10_000)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true
            });
        }

        public bool DatabaseEnabled { get; }

        public ChannelReader<SessionRecord> Sessions => _sessions.Reader;

        public ChannelReader<SmppConnectionEvent> Connections => _connections.Reader;

        public void Record(SessionRecord record)
        {
            try
            {
                _logger.LogInformation(
                    "Session completed: {Outcome} for {Destination} via {Server}, entry {EntryCode}, pin {PinEntryMs} ms, payx {PayxMs} ms, processing {ProcessingMs} ms, challenged {Challenged}",
                    record.Outcome, record.Msisdn, record.Server, record.EntryCode,
                    record.PinEntryMs, record.PayxMs, record.ProcessingMs, record.Challenged);

                if (DatabaseEnabled)
                {
                    _sessions.Writer.TryWrite(record);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Could not record session statistics: {Error}", ex.Message);
            }
        }

        public void Record(SmppConnectionEvent e)
        {
            if (DatabaseEnabled)
            {
                _connections.Writer.TryWrite(e);
            }
        }
    }

    /// <summary>
    /// Writes queued statistics to dbo.UssdSessions / dbo.SmppConnectionEvents in batches, and deletes
    /// records older than Statistics:RetentionMonths once a day. If the database is down, records are kept
    /// in memory (up to a limit) and written when it comes back.
    /// </summary>
    public class StatisticsWriter : BackgroundService
    {
        private const int MaxPending = 200_000;

        private readonly StatisticsRecorder _recorder;
        private readonly StatisticsConfig _cfg;
        private readonly string _connectionString;
        private readonly ILogger<StatisticsWriter> _logger;
        private readonly List<SessionRecord> _pendingSessions = new();
        private readonly List<SmppConnectionEvent> _pendingConnections = new();
        private DateTime _nextCleanupUtc = DateTime.MinValue;
        private bool _lastWriteFailed;

        public StatisticsWriter(StatisticsRecorder recorder, IOptions<Config> options, IConfiguration configuration,
            ILogger<StatisticsWriter> logger)
        {
            _recorder = recorder;
            _cfg = options.Value.Statistics ?? new StatisticsConfig();
            _connectionString = configuration.GetConnectionString("UssdDb");
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Yield();
            if (!_recorder.DatabaseEnabled)
            {
                _logger.LogWarning("Statistics database writing is disabled (Statistics:Enabled or ConnectionStrings:UssdDb).");
                return;
            }

            var interval = TimeSpan.FromSeconds(Math.Max(1, _cfg.FlushSeconds));
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    await Task.Delay(interval, stoppingToken);
                    await FlushAsync(stoppingToken);
                    await CleanupIfDueAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
            finally
            {
                // Write what's left on shutdown.
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await FlushAsync(cts.Token);
            }
        }

        private async Task FlushAsync(CancellationToken ct)
        {
            while (_recorder.Sessions.TryRead(out var s)) _pendingSessions.Add(s);
            while (_recorder.Connections.TryRead(out var c)) _pendingConnections.Add(c);

            if (_pendingSessions.Count == 0 && _pendingConnections.Count == 0)
            {
                return;
            }

            try
            {
                await using var connection = new SqlConnection(_connectionString);
                await connection.OpenAsync(ct);

                if (_pendingSessions.Count > 0)
                {
                    await BulkInsertAsync(connection, "dbo.UssdSessions", SessionsTable(_pendingSessions), ct);
                    _pendingSessions.Clear();
                }

                if (_pendingConnections.Count > 0)
                {
                    await BulkInsertAsync(connection, "dbo.SmppConnectionEvents", ConnectionsTable(_pendingConnections), ct);
                    _pendingConnections.Clear();
                }

                if (_lastWriteFailed)
                {
                    _logger.LogInformation("Statistics database writing recovered.");
                    _lastWriteFailed = false;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                if (!_lastWriteFailed)
                {
                    _logger.LogError("Could not write statistics to database ({Pending} records kept for retry): {Error}",
                        _pendingSessions.Count + _pendingConnections.Count, ex.Message);
                }

                _lastWriteFailed = true;
                Trim(_pendingSessions);
                Trim(_pendingConnections);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private void Trim<T>(List<T> list)
        {
            if (list.Count > MaxPending)
            {
                var drop = list.Count - MaxPending;
                list.RemoveRange(0, drop);
                _logger.LogWarning("Dropped {Count} oldest statistics records (database unavailable too long).", drop);
            }
        }

        private static async Task BulkInsertAsync(SqlConnection connection, string table, DataTable data, CancellationToken ct)
        {
            using var bulk = new SqlBulkCopy(connection) { DestinationTableName = table, BulkCopyTimeout = 60 };
            foreach (DataColumn column in data.Columns)
            {
                bulk.ColumnMappings.Add(column.ColumnName, column.ColumnName);
            }

            await bulk.WriteToServerAsync(data, ct);
        }

        private static DataTable SessionsTable(IEnumerable<SessionRecord> records)
        {
            var t = new DataTable();
            t.Columns.Add("StartedAt", typeof(DateTime));
            t.Columns.Add("EndedAt", typeof(DateTime));
            t.Columns.Add("Msisdn", typeof(string));
            t.Columns.Add("EntryCode", typeof(string));
            t.Columns.Add("Server", typeof(string));
            t.Columns.Add("Outcome", typeof(string));
            t.Columns.Add("Detail", typeof(string));
            t.Columns.Add("Challenged", typeof(bool));
            t.Columns.Add("ChallengePassed", typeof(bool));
            t.Columns.Add("TooFastReplies", typeof(int));
            t.Columns.Add("PinEntryMs", typeof(int));
            t.Columns.Add("PayxMs", typeof(int));
            t.Columns.Add("ProcessingMs", typeof(int));

            foreach (var r in records)
            {
                t.Rows.Add(
                    r.StartedAtUtc, r.EndedAtUtc,
                    Cut(r.Msisdn, 15), Cut(r.EntryCode, 20), Cut(r.Server, 60), Cut(r.Outcome, 30), Cut(r.Detail, 200),
                    r.Challenged, r.ChallengePassed, r.TooFastReplies,
                    (object)r.PinEntryMs ?? DBNull.Value, (object)r.PayxMs ?? DBNull.Value, (object)r.ProcessingMs ?? DBNull.Value);
            }

            return t;
        }

        private static DataTable ConnectionsTable(IEnumerable<SmppConnectionEvent> events)
        {
            var t = new DataTable();
            t.Columns.Add("At", typeof(DateTime));
            t.Columns.Add("Server", typeof(string));
            t.Columns.Add("PreviousState", typeof(string));
            t.Columns.Add("CurrentState", typeof(string));
            t.Columns.Add("ConnectedServers", typeof(int));
            t.Columns.Add("TotalServers", typeof(int));
            foreach (var e in events)
            {
                t.Rows.Add(e.AtUtc, Cut(e.Server, 60), Cut(e.PreviousState, 20), Cut(e.CurrentState, 20), e.ConnectedServers, e.TotalServers);
            }

            return t;
        }

        private static object Cut(string value, int max) =>
            value is null ? DBNull.Value : value.Length <= max ? value : value[..max];

        private async Task CleanupIfDueAsync(CancellationToken ct)
        {
            if (DateTime.UtcNow < _nextCleanupUtc)
            {
                return;
            }

            _nextCleanupUtc = DateTime.UtcNow.AddHours(24);
            var months = Math.Max(1, _cfg.RetentionMonths);
            try
            {
                await using var connection = new SqlConnection(_connectionString);
                await connection.OpenAsync(ct);
                var total = 0;
                foreach (var (table, column) in new[] { ("dbo.UssdSessions", "StartedAt"), ("dbo.SmppConnectionEvents", "At") })
                {
                    // Small batches so the table is never locked for long.
                    int deleted;
                    do
                    {
                        await using var cmd = new SqlCommand(
                            $"DELETE TOP (10000) FROM {table} WHERE {column} < DATEADD(MONTH, -@months, SYSUTCDATETIME())",
                            connection) { CommandTimeout = 120 };
                        cmd.Parameters.AddWithValue("@months", months);
                        deleted = await cmd.ExecuteNonQueryAsync(ct);
                        total += deleted;
                    }
                    while (deleted > 0);
                }

                if (total > 0)
                {
                    _logger.LogInformation("Statistics retention: deleted {Count} records older than {Months} months.", total, months);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("Statistics retention cleanup failed: {Error}", ex.Message);
                _nextCleanupUtc = DateTime.UtcNow.AddHours(1);
            }
        }
    }

    /// <summary>
    /// Every 30 s removes sessions whose prompt got no reply within Statistics:SessionTimeoutSeconds and
    /// records them as "Abandoned". Also stops unanswered sessions from staying in memory forever.
    /// </summary>
    public class SessionSweeper : BackgroundService
    {
        private readonly Repository _repository;
        private readonly StatisticsRecorder _recorder;
        private readonly TimeSpan _timeout;
        private readonly ILogger<SessionSweeper> _logger;

        public SessionSweeper(Repository repository, StatisticsRecorder recorder, IOptions<Config> options,
            ILogger<SessionSweeper> logger)
        {
            _repository = repository;
            _recorder = recorder;
            _logger = logger;
            _timeout = TimeSpan.FromSeconds(Math.Max(30, options.Value.Statistics?.SessionTimeoutSeconds ?? 120));
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Yield();
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    var now = DateTime.UtcNow;
                    foreach (var (msisdn, session) in _repository.RemoveExpired(_timeout))
                    {
                        _recorder.Record(new SessionRecord
                        {
                            StartedAtUtc = session.StartedUtc == default ? session.PromptSentUtc : session.StartedUtc,
                            EndedAtUtc = now,
                            Msisdn = SessionRecord.FullMsisdn(msisdn),
                            EntryCode = session.EntryCode,
                            Server = session.Server,
                            Outcome = SessionOutcome.Abandoned,
                            Detail = session.CurrentMenu == "50" ? "no reply to challenge" : "no reply to PIN prompt",
                            Challenged = session.Challenged,
                            ChallengePassed = session.ChallengePassed,
                            TooFastReplies = session.TooFastReplies
                        });
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Session sweep failed: {Error}", ex.Message);
                }
            }
        }
    }
}
