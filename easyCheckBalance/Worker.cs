using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using easyCheckBalance;
using easyCheckBalance.Core;
using easyCheckBalance.Models;
using JamaaTech.Smpp.Net.Client;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace easyCheckBalance
{

    public class Worker : BackgroundService
    {
        private readonly ILogger<Worker> _logger;
        private readonly IServiceProvider _provider;
        private readonly Config _config;
        private readonly SmppAccountRepository _accounts;
        private readonly StatisticsRecorder _stats;

        // One SMPP client per active row of dbo.SmppAccounts. All are connected at the same time
        // (active-active): a message is answered on the server it came from.
        private readonly List<SmppClient> _clients = new();

        [Obsolete]
        public Worker(ILogger<Worker> logger, IOptions<Config> options, IServiceProvider provider,
            SmppAccountRepository accounts, StatisticsRecorder stats)
        {
            _stats = stats;
            _logger = logger;
            _provider = provider;
            _config = options.Value;
            _accounts = accounts;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {

            await Task.CompletedTask;
        }

        public override async Task StartAsync(CancellationToken cancellationToken)
        {
            var accounts = await _accounts.GetAccountsAsync(cancellationToken);
            if (accounts.Count == 0)
            {
                _logger.LogCritical("No SMPP accounts configured (database and appsettings are empty).");
                return;
            }

            foreach (var account in accounts)
            {
                var client = CreateClient(account);
                _clients.Add(client);
                _logger.LogInformation("Starting SMPP connection {Name} as {SystemId}", client.Name, account.Username);
                client.Start();
            }

            await Task.Delay(500, cancellationToken);
        }

        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            foreach (var client in _clients)
            {
                try
                {
                    client.Shutdown();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Error shutting down SMPP connection {Name}: {Error}", client.Name, ex.Message);
                }
            }

            await base.StopAsync(cancellationToken);
        }

        [Obsolete]
        private SmppClient CreateClient(SmppAccount account)
        {
            var client = new SmppClient { Name = account.ToString() };
            client.Properties.Host = account.IPAddress;
            client.Properties.DefaultEncoding = JamaaTech.Smpp.Net.Lib.DataCoding.SMSCDefault;
            client.Properties.DefaultServiceType = "USSD";
            client.Properties.Port = account.Port;
            client.Properties.SystemID = account.Username;
            client.Properties.Password = account.Password;
            client.Properties.InterfaceVersion = JamaaTech.Smpp.Net.Lib.InterfaceVersion.v34;
            client.AutoReconnectDelay = 1000;
            client.ConnectionStateChanged += Client_ConnectionStateChanged;
            client.MessageSent += Client_MessageSent;
            client.MessageReceived += Client_MessageReceivedAsync;
            return client;
        }

        private void Client_MessageSent(object sender, MessageEventArgs e)
        {
            // Debug level: these two lines were ~60% of the log file. Enable Debug in Serilog to see them.
            _logger.LogDebug("Sent a message: {Destination} via {Server}", e.ShortMessage?.DestinationAddress, (sender as SmppClient)?.Name);
            _logger.LogDebug("Message: {Message}", System.Text.Json.JsonSerializer.Serialize(e.ShortMessage));
        }

        private void Client_ConnectionStateChanged(object sender, ConnectionStateChangedEventArgs e)
        {
            var name = (sender as SmppClient)?.Name;
            var connected = _clients.Count(c => c.ConnectionState == SmppConnectionState.Connected);
            _stats.Record(new SmppConnectionEvent
            {
                AtUtc = DateTime.UtcNow,
                Server = name,
                PreviousState = e.PreviousState.ToString(),
                CurrentState = e.CurrentState.ToString(),
                ConnectedServers = connected,
                TotalServers = _clients.Count
            });
            if (e.CurrentState == SmppConnectionState.Closed && e.PreviousState == SmppConnectionState.Connected)
            {
                // A server we were connected to went down.
                _logger.LogWarning("Connection state changed: {Server} {Previous} {Current} ({Connected}/{Total} servers connected)",
                    name, e.PreviousState.ToString(), e.CurrentState.ToString(), connected, _clients.Count);
            }
            else
            {
                _logger.LogInformation("Connection state changed: {Server} {Previous} {Current} ({Connected}/{Total} servers connected)",
                    name, e.PreviousState.ToString(), e.CurrentState.ToString(), connected, _clients.Count);
            }
        }

        [Obsolete]
        private async void Client_MessageReceivedAsync(object sender, MessageEventArgs e)
        {
            try
            {
                var client = sender as SmppClient ?? _clients.FirstOrDefault();
                var message = e.ShortMessage as TextMessage;
                if (client is null || message is null)
                {
                    return;
                }

                await ProcessAsync(client, message);
            }
            catch (Exception ex)
            {
                // async void: an unhandled exception here would crash the whole service.
                _logger.LogError("Unhandled error processing message: {Error}", ex.Message);
            }
        }

        /// <summary>
        /// Reply on the server the request came from; if that send fails, try the other connected servers.
        /// </summary>
        [Obsolete]
        private void Send(SmppClient preferred, TextMessage reply, int timeout)
        {
            try
            {
                preferred.SendMessage(reply, timeout);
            }
            catch (Exception ex)
            {
                foreach (var other in _clients.Where(c => c != preferred && c.ConnectionState == SmppConnectionState.Connected))
                {
                    try
                    {
                        _logger.LogWarning("Send via {Failed} failed ({Error}); retrying via {Other}", preferred.Name, ex.Message, other.Name);
                        other.SendMessage(reply, timeout);
                        return;
                    }
                    catch
                    {
                        // try the next server
                    }
                }

                throw;
            }
        }

        [Obsolete]
        public async Task ProcessAsync(SmppClient client, TextMessage message)
        {
            if (message.Text.StartsWith("Unknown Error"))
            {
                return;
            }

            var timer = Stopwatch.StartNew();
            Response response = null;

            var reply = new TextMessage
            {
                DestinationAddress = message.SourceAddress,
                RegisterDeliveryNotification = true,
                Tlv = message.Tlv,
                SessionId = message.SessionId,
            };

            if (_config.IsLimited && !_config.AllowList.Contains(message.SourceAddress))
            {
                reply.Text = "Macmiil, adeeggan hadda shaqo ayaa ka socota, fadlan maalin kale isku day. Mahadsanid! :)";
                Send(client, reply, 200);
                RecordSession(message, client, null, timer, SessionOutcome.Maintenance);
                return;
            }

            try
            {
                var responseder = _provider.GetRequiredService<Responder>();
                response = await responseder.ProcessAsync(message.SourceAddress[3..], message.Text, client.Name);
                if (response is null || string.IsNullOrWhiteSpace(response.Text))
                {
                    response = new Response
                    {
                        ResponseType = ResponseType.Notification,
                        Text = "Macasalaama!",
                        Outcome = SessionOutcome.Error,
                        Detail = "empty response"
                    };
                }

                reply.Text = response.Text;
                if (reply.Text.Length > 160)
                {
                    _logger.LogWarning("Truncating message from {0} to {1} characters.", reply.Text.Length, 160);

                    reply.Text = reply.Text.Substring(0, 160);
                }

                reply.HasPrompt = response.ResponseType == ResponseType.Prompt;
            }
            catch (Exception ex) when (ex is TypeInitializationException exception)
            {
                _logger.LogError($"Inner exception: {exception.InnerException.Message} -- {exception.InnerException.StackTrace}");
                response = new Response { ResponseType = ResponseType.Notification, Outcome = SessionOutcome.Error, Detail = exception.InnerException?.Message };
            }
            catch (Exception ex)
            {
                Logger.LogError(ex);
                _logger.LogError("Exception when contacting Soap Service: {0} -- {1}", ex.Message, ex.StackTrace);

                reply.Text = "Waanu ka xunnahay, qalad ayaa dhacay, fadlan mar kale isku day. :(";
                response = new Response { ResponseType = ResponseType.Notification, Outcome = SessionOutcome.Error, Detail = ex.Message };
            }

            try
            {
                // Don't write customer balances to the log.
                var logText = reply.Text?.Contains("Haadhaagagu") == true ? "[balance]" : reply.Text;
                _logger.LogInformation("Replying with: {Text} to {Destination} via {Server}", logText, reply.DestinationAddress, client.Name);
                Send(client, reply, 500);
                RecordSession(message, client, response, timer);
                return;
            }
            catch (Exception ex) when (ex is JamaaTech.Smpp.Net.Lib.SmppException smppException)
            {
                _logger.LogError($"SMPP exception occurred: {smppException.Message} - {smppException.InnerException?.Message}");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Exception occurred: {ex.Message} -- {ex.InnerException?.Message}");
            }

            // If we run this far, something is wrong.
            reply.Text = "Waanu ka xunnahay, qalad ayaa dhacay, fadlan mar kale isku day. :(";
            try
            {
                Send(client, reply, 5);
            }
            catch (Exception ex)
            {
                _logger.LogError("Could not send error reply to {Destination}: {Error}", reply.DestinationAddress, ex.Message);
            }

            RecordSession(message, client, response, timer, SessionOutcome.Error, "reply could not be sent");
        }

        /// <summary>
        /// Records the session for statistics when it ended with this message (a notification).
        /// Prompts (session continues) are not recorded; unanswered prompts are recorded later as "Abandoned".
        /// </summary>
        private void RecordSession(TextMessage message, SmppClient client, Response response, Stopwatch timer,
            string outcome = null, string detail = null)
        {
            if (outcome is null && response?.ResponseType == ResponseType.Prompt)
            {
                return;
            }

            var session = response?.Session;
            var now = DateTime.UtcNow;
            _stats.Record(new SessionRecord
            {
                StartedAtUtc = session is not null && session.StartedUtc != default ? session.StartedUtc : now,
                EndedAtUtc = now,
                Msisdn = SessionRecord.FullMsisdn(message.SourceAddress),
                EntryCode = session?.EntryCode,
                Server = session?.Server ?? client.Name,
                Outcome = outcome ?? response?.Outcome ?? SessionOutcome.Error,
                Detail = detail ?? response?.Detail,
                Challenged = session?.Challenged ?? false,
                ChallengePassed = session?.ChallengePassed ?? false,
                TooFastReplies = session?.TooFastReplies ?? 0,
                PinEntryMs = session?.PinEntryMs,
                PayxMs = session?.PayxMs,
                ProcessingMs = (int)timer.ElapsedMilliseconds
            });
        }
    }

}
