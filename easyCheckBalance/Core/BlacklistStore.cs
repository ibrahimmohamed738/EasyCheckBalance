//  ---------------------------------------------------------------------------------
//  Copyright © eDahab. All rights reserved.
//  ---------------------------------------------------------------------------------

using easyCheckBalance.Models;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace easyCheckBalance.Core
{
    /// <summary>
    /// In-memory copy of dbo.UssdBlacklist (SQL Server), keyed by the last 9 digits of the MSISDN.
    /// Lookups never touch the database; <see cref="BlacklistRefresher"/> reloads it periodically.
    /// </summary>
    public class BlacklistStore
    {
        private volatile HashSet<string> _numbers = new();

        public int Count => _numbers.Count;

        public bool Contains(string key) => _numbers.Contains(key);

        public void Replace(HashSet<string> numbers) => _numbers = numbers;

        public static string Key(string msisdn)
        {
            var digits = new string((msisdn ?? "").Where(char.IsDigit).ToArray());
            return digits.Length > 9 ? digits[^9..] : digits;
        }
    }

    /// <summary>Loads active, unexpired numbers from dbo.UssdBlacklist on start-up and every few minutes.</summary>
    public class BlacklistRefresher : BackgroundService
    {
        private const string Query =
            "SELECT Msisdn FROM dbo.UssdBlacklist " +
            "WHERE IsActive = 1 AND (ExpiresAt IS NULL OR ExpiresAt > SYSUTCDATETIME())";

        private readonly BlacklistStore _store;
        private readonly ILogger<BlacklistRefresher> _logger;
        private readonly string _connectionString;
        private readonly TimeSpan _interval;

        public BlacklistRefresher(BlacklistStore store, IConfiguration configuration, IOptions<Config> options,
            ILogger<BlacklistRefresher> logger)
        {
            _store = store;
            _logger = logger;
            _connectionString = configuration.GetConnectionString("UssdDb");
            var minutes = options.Value.AntiAbuse?.BlacklistRefreshMinutes ?? 5;
            _interval = TimeSpan.FromMinutes(Math.Max(1, minutes));
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (string.IsNullOrWhiteSpace(_connectionString))
            {
                _logger.LogWarning("ConnectionStrings:UssdDb is not set; the database blacklist is disabled.");
                return;
            }

            // Let the host finish starting first: nothing here may ever stop the USSD service.
            await Task.Yield();

            using var timer = new PeriodicTimer(_interval);
            do
            {
                try
                {
                    await LoadAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // e.g. a missing Microsoft.Data.SqlClient DLL on the server (thrown before LoadAsync's own try).
                    _logger.LogError("Blacklist loader failed (keeping {Count} cached numbers): {Error}",
                        _store.Count, ex.Message);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }

        private async Task LoadAsync(CancellationToken ct)
        {
            try
            {
                var numbers = new HashSet<string>();
                await using var connection = new SqlConnection(_connectionString);
                await connection.OpenAsync(ct);
                await using var command = new SqlCommand(Query, connection) { CommandTimeout = 15 };
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var key = BlacklistStore.Key(reader.GetString(0));
                    if (key.Length > 0)
                    {
                        numbers.Add(key);
                    }
                }

                if (numbers.Count != _store.Count)
                {
                    _logger.LogInformation("Blacklist loaded from database: {Count} numbers.", numbers.Count);
                }

                _store.Replace(numbers);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                // Keep the last good list if the database is unreachable.
                _logger.LogError("Could not load blacklist from database (keeping {Count} cached numbers): {Error}",
                    _store.Count, ex.Message);
            }
        }
    }
}
