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
    /// human reaction-time checks and strikes, and blocks abusive numbers for a while.
    /// Registered as a singleton; state is in memory (resets when the service restarts).
    /// </summary>
    public class AntiAbuseGuard
    {
        private class Tracker
        {
            public readonly object Lock = new();
            public readonly Queue<DateTime> Sessions = new();
            public readonly Queue<DateTime> Strikes = new();
            public DateTime BlockedUntil = DateTime.MinValue;
            public DateTime LastSeen = DateTime.UtcNow;
        }

        private readonly ConcurrentDictionary<string, Tracker> _trackers = new();
        private readonly AntiAbuseConfig _cfg;
        private readonly HashSet<string> _whitelist;
        private readonly ILogger<AntiAbuseGuard> _logger;
        private DateTime _lastCleanup = DateTime.UtcNow;

        public AntiAbuseGuard(IOptions<Config> options, ILogger<AntiAbuseGuard> logger)
        {
            _cfg = options.Value.AntiAbuse ?? new AntiAbuseConfig();
            _logger = logger;
            _whitelist = new HashSet<string>(
                (_cfg.Whitelist ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(Key));
        }

        public int MinHumanResponseMs => _cfg.MinHumanResponseMs;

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

        private static void Prune(Queue<DateTime> q, DateTime olderThan)
        {
            while (q.Count > 0 && q.Peek() < olderThan)
            {
                q.Dequeue();
            }
        }

        /// <summary>Returns true if the number is blocked; remaining = time left on the block.</summary>
        public bool IsBlocked(string msisdn, out TimeSpan remaining)
        {
            remaining = TimeSpan.Zero;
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

                Prune(t.Sessions, now.AddDays(-1));
                Prune(t.Strikes, now.AddMinutes(-_cfg.StrikeWindowMinutes));
                t.Sessions.Enqueue(now);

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
                                 || lastMinute >= Math.Max(2, _cfg.MaxSessionsPerMinute)
                                 || lastHour > _cfg.MaxSessionsPerHour / 2;

                return _cfg.ChallengeWhenSuspicious && suspicious ? GuardDecision.Challenge : GuardDecision.Allow;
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
                Prune(t.Strikes, now.AddMinutes(-_cfg.StrikeWindowMinutes));
                t.Strikes.Enqueue(now);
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
            t.BlockedUntil = now.AddMinutes(_cfg.BlockMinutes);
            t.Strikes.Clear();
            _logger.LogWarning("Blocked {Msisdn} for {Minutes} min (suspected auto-clicker): {Reason}",
                msisdn, _cfg.BlockMinutes, reason);
        }

        // Drop numbers not seen for a day so memory does not grow forever.
        private void Cleanup()
        {
            var now = DateTime.UtcNow;
            if (now - _lastCleanup < TimeSpan.FromMinutes(10))
            {
                return;
            }

            _lastCleanup = now;
            foreach (var kv in _trackers)
            {
                if (kv.Value.LastSeen < now.AddDays(-1) && kv.Value.BlockedUntil < now)
                {
                    _trackers.TryRemove(kv.Key, out _);
                }
            }
        }
    }
}
