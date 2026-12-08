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

        // Rate limits on new sessions (*340*1#) per MSISDN. Sessions that fail because of a
        // system error (PayX down/timeout) are not counted.
        public int MaxSessionsPerMinute { get; set; } = 3;
        public int MaxSessionsPerHour { get; set; } = 20;
        public int MaxSessionsPerDay { get; set; } = 60;

        // A reply to a prompt arriving faster than this (ms after the prompt was sent) is treated
        // as machine input. Bots seen in production reply in ~500-800 ms; 1% of real replies are < ~1.5 s.
        public int MinHumanResponseMs { get; set; } = 1200;

        // Strikes (too-fast replies, failed challenges, retries on a locked account) before a block.
        public int StrikesBeforeBlock { get; set; } = 3;
        public int StrikeWindowMinutes { get; set; } = 60;

        // First block lasts BlockMinutes; each repeat block within RepeatOffenderWindowHours is
        // multiplied by BlockEscalationFactor, up to MaxBlockMinutes (default 60 min -> 6 h -> 24 h).
        public int BlockMinutes { get; set; } = 60;
        public int BlockEscalationFactor { get; set; } = 6;
        public int MaxBlockMinutes { get; set; } = 1440;
        public int RepeatOffenderWindowHours { get; set; } = 48;

        // Show a "press N" challenge before the PIN prompt when a number looks suspicious.
        public bool ChallengeWhenSuspicious { get; set; } = true;

        // Comma-separated MSISDNs never limited (e.g. test numbers).
        public string Whitelist { get; set; } = "";

        // Comma-separated MSISDNs always refused (known bots), in addition to dbo.UssdBlacklist.
        public string Blocklist { get; set; } = "";

        // How often the dbo.UssdBlacklist table (ConnectionStrings:UssdDb) is reloaded.
        public int BlacklistRefreshMinutes { get; set; } = 5;
    }
}
