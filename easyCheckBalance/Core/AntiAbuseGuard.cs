//  ---------------------------------------------------------------------------------
//  Copyright © eDahab. All rights reserved.
//  ---------------------------------------------------------------------------------

using System.Collections.Concurrent;
using easyCheckBalance.Models;
using Microsoft.Extensions.Options;

namespace easyCheckBalance.Core
{
    public enum GuardDecision
    {
        Allow,
        Challenge,
        Blocked
    }

    /// <summary>
    /// Detects auto-clicker / scripted USSD usage per MSISDN using rate limits,
    /// human reaction-time checks and strikes, and blocks abusive numbers with escalating durations.
    /// Registered as a singleton; state is in memory (resets when the service restarts).
    /// </summary>
    public class AntiAbuseGuard
    {
        private class Tracker
        {
            public readonly object Lock = new();
            public readonly List<DateTime> Sessions = new();
            public readonly List<DateTime> Strikes = new();
            public DateTime BlockedUntil = DateTime.MinValue;
            public DateTime LastBlockAt = DateTime.MinValue;
            public int Offenses;
            public DateTime LastSeen = DateTime.UtcNow;
        }

        private readonly ConcurrentDictionary<string, Tracker> _trackers = new();
        private readonly AntiAbuseConfig _cfg;
        private readonly HashSet<string> _whitelist;
        private readonly HashSet<string> _blocklist;
        private readonly ILogger<AntiAbuseGuard> _logger;
        private readonly BlacklistStore _dbBlacklist;
        private DateTime _lastCleanup = DateTime.UtcNow;

        public AntiAbuseGuard(IOptions<Config> options, ILogger<AntiAbuseGuard> logger, BlacklistStore dbBlacklist)
        {
            _dbBlacklist = dbBlacklist;
            _cfg = options.Value.AntiAbuse ?? new AntiAbuseConfig();
            _logger = logger;
            _whitelist = ParseList(_cfg.Whitelist);
            _blocklist = ParseList(_cfg.Blocklist);
        }

        private static HashSet<string> ParseList(string value) =>
            new((value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Key));

        private bool Exempt(string msisdn) => !_cfg.Enabled || _whitelist.Contains(Key(msisdn));

        // Use the last 9 digits so 2526xxxxxxx, 06xxxxxxx and 6xxxxxxxx map to the same number.
        private static string Key(string msisdn)
        {
            var digits = new string((msisdn ?? "").Where(char.IsDigit).ToArray());
            return digits.Length > 9 ? digits[^9..] : digits;
        }

        private Tracker Get(string msisdn)
        {
            var t = _trackers.GetOrAdd(Key(msisdn), _ => new Tracker());
            t.LastSeen = DateTime.UtcNow;
            return t;
        }

        /// <summary>True if the number is on the configured permanent blocklist.</summary>
        public bool IsBlocklisted(string msisdn)
        {
            if (!_cfg.Enabled)
            {
                return false;
            }

            var key = Key(msisdn);
            return _blocklist.Contains(key) || _dbBlacklist.Contains(key);
        }

        /// <summary>Returns true if the number is blocked; remaining = time left on the block.</summary>
        public bool IsBlocked(string msisdn, out TimeSpan remaining)
        {
            remaining = TimeSpan.Zero;
            if (IsBlocklisted(msisdn))
            {
                remaining = TimeSpan.MaxValue;
                return true;
            }

            if (Exempt(msisdn) || !_trackers.TryGetValue(Key(msisdn), out var t))
            {
                return false;
            }

            lock (t.Lock)
            {
                var now = DateTime.UtcNow;
                if (t.BlockedUntil > now)
                {
                    remaining = t.BlockedUntil - now;
                    return true;
                }
            }

            return false;
        }

        /// <summary>Call when a new session starts (*340*1#).</summary>
        public GuardDecision OnSessionStart(string msisdn)
        {
            if (IsBlocklisted(msisdn))
            {
                return GuardDecision.Blocked;
            }

            if (Exempt(msisdn))
            {
                return GuardDecision.Allow;
            }

            Cleanup();

            var now = DateTime.UtcNow;
            var t = Get(msisdn);
            lock (t.Lock)
            {
                if (t.BlockedUntil > now)
                {
                    return GuardDecision.Blocked;
                }

                t.Sessions.RemoveAll(x => x < now.AddDays(-1));
                t.Strikes.RemoveAll(x => x < now.AddMinutes(-_cfg.StrikeWindowMinutes));
                t.Sessions.Add(now);

                var lastMinute = t.Sessions.Count(x => x > now.AddMinutes(-1));
                var lastHour = t.Sessions.Count(x => x > now.AddHours(-1));
                var lastDay = t.Sessions.Count;

                string reason = null;
                if (lastMinute > _cfg.MaxSessionsPerMinute) reason = $"{lastMinute} sessions in 1 minute";
                else if (lastHour > _cfg.MaxSessionsPerHour) reason = $"{lastHour} sessions in 1 hour";
                else if (lastDay > _cfg.MaxSessionsPerDay) reason = $"{lastDay} sessions in 24 hours";

                if (reason != null)
                {
                    BlockLocked(t, msisdn, now, reason);
                    return GuardDecision.Blocked;
                }

                var suspicious = t.Strikes.Count > 0
                                 || t.Offenses > 0
                                 || lastMinute >= Math.Max(2, _cfg.MaxSessionsPerMinute)
                                 || lastHour > _cfg.MaxSessionsPerHour / 2;

                return _cfg.ChallengeWhenSuspicious && suspicious ? GuardDecision.Challenge : GuardDecision.Allow;
            }
        }

        /// <summary>
        /// Call when a session failed because of a system error (e.g. PayX down), so customer retries
        /// during an outage do not count towards the rate limits.
        /// </summary>
        public void RefundSession(string msisdn)
        {
            if (Exempt(msisdn) || !_trackers.TryGetValue(Key(msisdn), out var t))
            {
                return;
            }

            lock (t.Lock)
            {
                if (t.Sessions.Count > 0)
                {
                    t.Sessions.RemoveAt(t.Sessions.Count - 1);
                }
            }
        }

        /// <summary>
        /// Call when the user replies to a prompt. Returns true if the reply came faster than a human could
        /// type it (a strike is recorded).
        /// </summary>
        public bool IsTooFast(string msisdn, DateTime promptSentUtc)
        {
            if (promptSentUtc == default)
            {
                return false;
            }

            var elapsedMs = (DateTime.UtcNow - promptSentUtc).TotalMilliseconds;
            _logger.LogInformation("Response time for {Msisdn}: {ElapsedMs:N0} ms", msisdn, elapsedMs);

            if (Exempt(msisdn) || elapsedMs >= _cfg.MinHumanResponseMs)
            {
                return false;
            }

            AddStrike(msisdn, $"reply after {elapsedMs:N0} ms (< {_cfg.MinHumanResponseMs} ms)");
            return true;
        }

        /// <summary>Record suspicious behaviour; blocks the number once StrikesBeforeBlock is reached.</summary>
        public void AddStrike(string msisdn, string reason)
        {
            if (Exempt(msisdn))
            {
                return;
            }

            var now = DateTime.UtcNow;
            var t = Get(msisdn);
            lock (t.Lock)
            {
                t.Strikes.RemoveAll(x => x < now.AddMinutes(-_cfg.StrikeWindowMinutes));
                t.Strikes.Add(now);
                _logger.LogWarning("Auto-clicker strike {Count}/{Max} for {Msisdn}: {Reason}",
                    t.Strikes.Count, _cfg.StrikesBeforeBlock, msisdn, reason);

                if (t.Strikes.Count >= _cfg.StrikesBeforeBlock)
                {
                    BlockLocked(t, msisdn, now, $"{t.Strikes.Count} strikes");
                }
            }
        }

        private void BlockLocked(Tracker t, string msisdn, DateTime now, string reason)
        {
            if (now - t.LastBlockAt > TimeSpan.FromHours(_cfg.RepeatOffenderWindowHours))
            {
                t.Offenses = 0;
            }

            t.Offenses++;
            t.LastBlockAt = now;

            var minutes = (double)_cfg.BlockMinutes;
            for (var i = 1; i < t.Offenses && minutes < _cfg.MaxBlockMinutes; i++)
            {
                minutes *= Math.Max(1, _cfg.BlockEscalationFactor);
            }

            minutes = Math.Min(minutes, Math.Max(_cfg.BlockMinutes, _cfg.MaxBlockMinutes));

            t.BlockedUntil = now.AddMinutes(minutes);
            t.Strikes.Clear();
            _logger.LogWarning("Blocked {Msisdn} for {Minutes} min (offense {Offense}, suspected auto-clicker): {Reason}",
                msisdn, minutes, t.Offenses, reason);
        }

        // Drop numbers not seen for longer than the repeat-offender window so memory does not grow forever.
        private void Cleanup()
        {
            var now = DateTime.UtcNow;
            if (now - _lastCleanup < TimeSpan.FromMinutes(10))
            {
                return;
            }

            _lastCleanup = now;
            var keepFor = TimeSpan.FromHours(Math.Max(24, _cfg.RepeatOffenderWindowHours));
            foreach (var kv in _trackers)
            {
                if (now - kv.Value.LastSeen > keepFor && kv.Value.BlockedUntil < now)
                {
                    _trackers.TryRemove(kv.Key, out _);
                }
            }
        }
    }
}
