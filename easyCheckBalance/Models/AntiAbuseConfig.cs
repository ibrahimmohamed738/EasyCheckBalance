//  ---------------------------------------------------------------------------------
//  Copyright © eDahab. All rights reserved.
//  ---------------------------------------------------------------------------------

namespace easyCheckBalance.Models
{
    /// <summary>
    /// Settings for detecting and blocking automated (auto-clicker) USSD usage.
    /// </summary>
    public class AntiAbuseConfig
    {
        public bool Enabled { get; set; } = true;

        // Rate limits on new sessions (*340*1#) per MSISDN.
        public int MaxSessionsPerMinute { get; set; } = 3;
        public int MaxSessionsPerHour { get; set; } = 20;
        public int MaxSessionsPerDay { get; set; } = 60;

        // A reply to a prompt arriving faster than this (ms after the prompt was sent)
        // is treated as machine input. Calibrate using the "Response time" log lines.
        public int MinHumanResponseMs { get; set; } = 2500;

        // Strikes (too-fast replies, failed challenges) before the number is blocked.
        public int StrikesBeforeBlock { get; set; } = 3;
        public int StrikeWindowMinutes { get; set; } = 60;

        public int BlockMinutes { get; set; } = 60;

        // Show a random-code challenge before the PIN prompt when a number looks suspicious.
        public bool ChallengeWhenSuspicious { get; set; } = true;

        // Comma-separated MSISDNs never limited (e.g. test numbers).
        public string Whitelist { get; set; } = "";
    }
}
