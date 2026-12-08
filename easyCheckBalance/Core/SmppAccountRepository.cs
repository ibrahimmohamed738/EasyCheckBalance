//  ---------------------------------------------------------------------------------
//  Copyright © eDahab. All rights reserved.
//  ---------------------------------------------------------------------------------

using easyCheckBalance.Models;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace easyCheckBalance.Core
{
    /// <summary>
    /// Reads the SMPP accounts from dbo.SmppAccounts (ConnectionStrings:UssdDb).
    /// If the database can't be read, falls back to the single account in appsettings (Config:IPAddress...),
    /// so the USSD service can still start during a database outage.
    /// </summary>
    public class SmppAccountRepository
    {
        private const string Query =
            "SELECT Name, IPAddress, Port, Username, Password FROM dbo.SmppAccounts " +
            "WHERE IsActive = 1 ORDER BY Priority, Id";

        private readonly string _connectionString;
        private readonly Config _config;
        private readonly ILogger<SmppAccountRepository> _logger;

        public SmppAccountRepository(IConfiguration configuration, IOptions<Config> options,
            ILogger<SmppAccountRepository> logger)
        {
            _connectionString = configuration.GetConnectionString("UssdDb");
            _config = options.Value;
            _logger = logger;
        }

        public async Task<List<SmppAccount>> GetAccountsAsync(CancellationToken ct)
        {
            if (!string.IsNullOrWhiteSpace(_connectionString))
            {
                try
                {
                    var accounts = await ReadFromDatabaseAsync(ct);
                    if (accounts.Count > 0)
                    {
                        _logger.LogInformation("Loaded {Count} SMPP account(s) from database: {Accounts}",
                            accounts.Count, string.Join(", ", accounts));
                        return accounts;
                    }

                    _logger.LogWarning("dbo.SmppAccounts has no active rows; using appsettings.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError("Could not read SMPP accounts from database, using appsettings: {Error}", ex.Message);
                }
            }

            var fallback = new List<SmppAccount>();
            if (!string.IsNullOrWhiteSpace(_config.IPAddress))
            {
                fallback.Add(new SmppAccount
                {
                    Name = "appsettings",
                    IPAddress = _config.IPAddress,
                    Port = _config.Port,
                    Username = _config.Username,
                    Password = _config.Password
                });
            }

            return fallback;
        }

        private async Task<List<SmppAccount>> ReadFromDatabaseAsync(CancellationToken ct)
        {
            var accounts = new List<SmppAccount>();
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(ct);
            await using var command = new SqlCommand(Query, connection) { CommandTimeout = 15 };
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                accounts.Add(new SmppAccount
                {
                    Name = reader.GetString(0),
                    IPAddress = reader.GetString(1).Trim(),
                    Port = reader.GetInt32(2),
                    Username = reader.GetString(3),
                    Password = reader.GetString(4)
                });
            }

            return accounts;
        }
    }
}
