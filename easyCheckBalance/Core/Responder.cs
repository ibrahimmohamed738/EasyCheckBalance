//  ---------------------------------------------------------------------------------
//  Copyright © eDahab. All rights reserved.
//  ---------------------------------------------------------------------------------

using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace easyCheckBalance.Core
{

    public class Responder
    {
        private readonly Config _config;
        private Session _session;
        private readonly Repository _repository;
        private readonly DahabAPI _dahab;
        private readonly AntiAbuseGuard _guard;
        private readonly ILogger<Responder> _logger;
        private const string WrongInput = "[-eDahab Service-]\nCosdigani waa mid khaldan, Fadlan mar kale isku day codsi sax ah.\n*340#";
        private const string WrongPin = "[-eDahab Service-]\nLambarka sirta ahi waa khalad.";
        private const string EnterPin = "Geli lambarka sirta ah";
        private const string BalanceMsg = "[-eDahab Service-]\nHaadhaagagu Waa\n";
        private const string AdsMessage = "Wac *101# oo kushubo internet iyo ku hadal";
        private const string ChallengeMsg = "[-eDahab Service-]\nXaqiijin: riix {0} si aad u sii wadato.\n(Ha gelin lambarka sirta ah)";
        private const string ChallengeRetryMsg = "[-eDahab Service-]\nHa gelin lambarka sirta ah halkan.\nRiix {0} si aad u sii wadato.";
        private const string BlocklistedMsg = "[-eDahab Service-]\nLambarkan laguma isticmaali karo adeeggan. Fadlan la xiriir xarunta macaamiisha 333.";
        private const string ChallengeFailed = "[-eDahab Service-]\nXaqiijintu waa khalad. Fadlan mar kale isku day.";
        private const string BlockedMsg = "[-eDahab Service-]\nCodsiyo badan ayaa laga diray lambarkaaga. Fadlan isku day {0} daqiiqo kadib.";
        private const string MenuChallenge = "50";
        private const string MenuPin = "100";
        private const string AdsMessagePL = "Wac *102# oo kushubo internet iyo ku hadal";

        public Responder(IOptions<Config> options, Repository repository, DahabAPI dahab, AntiAbuseGuard guard, ILogger<Responder> logger)
        {
            _logger = logger;
            _guard = guard;
            _config = options.Value;
            _repository = repository;
            _dahab = dahab;
        }

        public async Task<Response> ProcessAsync(string msisdn, string text)
        {
            await Task.CompletedTask;

            string[] stringSeparators = new string[] { "*", "#" };
            string[] result = text.Split(stringSeparators, StringSplitOptions.RemoveEmptyEntries);

            // A new session starts with *340*1# or just *340# (short code from Config:ShortCode).
            // Replies (PIN, challenge digit) never contain * or #, so they can't be mistaken for a dial.
            var shortCode = new string((_config.ShortCode ?? "*340#").Where(char.IsDigit).ToArray());
            var isDial = text.Contains('*') || text.Contains('#');
            var isStart = (result.Length == 2 && result[1] == "1")
                          || (isDial && result.Length == 1 && result[0] == shortCode);

            if (isStart)
            {
                _session = new Session
                {
                    MSISDN = NormalizePhone(msisdn),
                    CurrentMenu = "0",
                    //EdahabUser = await _dahab.GetUserInfo(msisdn)
                };
                //if (_session.EdahabUser is null)
                //{
                //    return await Task.Run(() => GetResponse(_session.MSISDN, ResponseType.Notification, "This number is not register in eDahab."));
                //}

                //if (!_session.EdahabUser.IsBarred.Equals("No", StringComparison.OrdinalIgnoreCase) || _session.EdahabUser.Status.Equals("S", StringComparison.OrdinalIgnoreCase))
                //{
                //    return await Task.Run(() => GetResponse(_session.MSISDN, ResponseType.Notification, "Your mobile number is barred or suspended.\nPlease contact customer care 333 or 111"));
                //}

                switch (_guard.OnSessionStart(msisdn))
                {
                    case GuardDecision.Blocked:
                        return Blocked(msisdn);
                    case GuardDecision.Challenge:
                        return Challenge(msisdn);
                }

                _session.CurrentMenu = MenuPin;
                return GetResponse(msisdn, ResponseType.Prompt, EnterPin);
            }
            _session = _repository.GetSession(msisdn);

            if (_session is null)
            {
                return GetResponse(msisdn, ResponseType.Notification, WrongInput);
            }

            if (_guard.IsBlocked(msisdn, out _))
            {
                return Blocked(msisdn);
            }

            // Machine-speed reply (auto-clicker): record a strike and, unless now blocked, ask for a challenge
            // instead of using the input. The PIN is NOT sent to the balance API in this case.
            if (_guard.IsTooFast(msisdn, _session.PromptSentUtc))
            {
                return _guard.IsBlocked(msisdn, out _) ? Blocked(msisdn) : Challenge(msisdn);
            }

            if (_session.CurrentMenu == MenuChallenge)
            {
                var answer = (text ?? "").Trim();
                if (answer == _session.ChallengeCode)
                {
                    _session.ChallengeCode = null;
                    _session.CurrentMenu = MenuPin;
                    return GetResponse(msisdn, ResponseType.Prompt, EnterPin);
                }

                // Never log the answer itself: it may be the customer's PIN.
                var looksLikePin = answer.Length >= 4 && answer.All(char.IsDigit);
                _logger.LogInformation("Wrong challenge answer from {Msisdn}: length {Length}, digits only {Digits}",
                    msisdn, answer.Length, answer.All(char.IsDigit));

                // Real customers often type their PIN out of habit: explain once, without a strike.
                if (looksLikePin && !_session.ChallengeGraceUsed)
                {
                    _session.ChallengeGraceUsed = true;
                    return Challenge(msisdn, ChallengeRetryMsg);
                }

                _guard.AddStrike(msisdn, "failed challenge");
                return _guard.IsBlocked(msisdn, out _)
                    ? Blocked(msisdn)
                    : GetResponse(msisdn, ResponseType.Notification, ChallengeFailed);
            }

            if (_session.CurrentMenu == MenuPin)
            {
                var balanceResponse = await _dahab.GetBalancePayxNew(_session.MSISDN, text);

                if (balanceResponse.Success)
                {
                    if (_session.MSISDN.StartsWith("65"))
                    {
                        return GetResponse(
                            msisdn,
                            ResponseType.Notification,
                            BalanceMsg +
                            $"Dollar: ${balanceResponse.Data.Dollar.Balance:N2}\n" +
                            $"Shilling: {balanceResponse.Data.Shl.Balance:N0}\n" +
                            $"USD Frozen: ${balanceResponse.Data.Dollar.FrBalance:N2}\n" +
                            $"SHL Frozen: {balanceResponse.Data.Shl.FrBalance:N0}\n" +
                            AdsMessage);
                    }
                    else
                        return GetResponse(
                            msisdn,
                            ResponseType.Notification,
                            BalanceMsg +
                            $"Dollar: ${balanceResponse.Data.Dollar.Balance:N2}\n" +
                            $"USD Frozen: ${balanceResponse.Data.Dollar.FrBalance:N2}\n" +
                            AdsMessage);
                }
                else
                {
                    if (balanceResponse.IsSystemError)
                    {
                        // Our fault (PayX down / timeout): don't let customer retries count as abuse.
                        _guard.RefundSession(msisdn);
                    }
                    else if (balanceResponse.Message?.Contains("been blocked", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        // PIN account is locked; repeated tries (seen from scripts) count as strikes.
                        _guard.AddStrike(msisdn, "retry on locked account");
                    }

                    return GetResponse(msisdn, ResponseType.Notification, balanceResponse.Message);
                }
            }
            else
            {
                return GetResponse(msisdn, ResponseType.Notification, WrongInput);
            }

        }

        private Response Challenge(string msisdn, string template = ChallengeMsg)
        {
            _session.ChallengeCode = RandomNumberGenerator.GetInt32(1, 10).ToString();
            _session.CurrentMenu = MenuChallenge;
            return GetResponse(msisdn, ResponseType.Prompt, string.Format(template, _session.ChallengeCode));
        }

        private Response Blocked(string msisdn)
        {
            if (_guard.IsBlocklisted(msisdn))
            {
                return GetResponse(msisdn, ResponseType.Notification, BlocklistedMsg);
            }

            _guard.IsBlocked(msisdn, out var remaining);
            var minutes = Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes));
            return GetResponse(msisdn, ResponseType.Notification, string.Format(BlockedMsg, minutes));
        }

        private Response GetResponse(string msisdn, ResponseType type, string message)
        {
            if (type == ResponseType.Prompt)
            {
                _session.PromptSentUtc = DateTime.UtcNow;
                _repository.SaveSession(msisdn, _session);
            }

            return new()
            {
                ResponseType = type,
                Text = message
            };
        }

        private string NormalizePhone(string input)
        {
            if (input.StartsWith("65") || input.StartsWith("66"))
            {
                return input;
            }

            if (input.StartsWith("065") || input.StartsWith("66"))
            {
                return input[1..];
            }

            return "65" + input;
        }
    }
}
