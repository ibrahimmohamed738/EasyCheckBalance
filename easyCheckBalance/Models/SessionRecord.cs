//  ---------------------------------------------------------------------------------
//  Copyright © eDahab. All rights reserved.
//  ---------------------------------------------------------------------------------

namespace easyCheckBalance.Models
{
    /// <summary>How a USSD session ended. Stored as text in dbo.UssdSessions.Outcome.</summary>
    public static class SessionOutcome
    {
        public const string BalanceShown = "BalanceShown";
        public const string WrongPin = "WrongPin";
        public const string PinLastAttempt = "PinLastAttempt";      // "will be blocked after the next attempt"
        public const string AccountLocked = "AccountLocked";        // "you've been blocked"
        public const string FirstLogin = "FirstLogin";              // must change PIN first
        public const string NotRegistered = "NotRegistered";        // "No Data Found"
        public const string Declined = "Declined";                  // any other PayX refusal
        public const string PayxUnavailable = "PayxUnavailable";    // timeout / connection error / 5xx
        public const string ChallengeFailed = "ChallengeFailed";
        public const string Blocked = "Blocked";                    // auto-clicker guard
        public const string Blacklisted = "Blacklisted";
        public const string Abandoned = "Abandoned";                // prompt sent, no reply
        public const string InvalidRequest = "InvalidRequest";      // reply without a session, unknown menu
        public const string Maintenance = "Maintenance";            // Config:IsLimited
        public const string Error = "Error";                        // unexpected exception
    }

    /// <summary>One completed USSD session (row of dbo.UssdSessions). Never contains the PIN or balances.</summary>
    public class SessionRecord
    {
        public DateTime StartedAtUtc { get; set; }
        public DateTime EndedAtUtc { get; set; }
        public string Msisdn { get; set; }
        public string EntryCode { get; set; }
        public string Server { get; set; }
        public string Outcome { get; set; }
        public string Detail { get; set; }
        public bool Challenged { get; set; }
        public bool ChallengePassed { get; set; }
        public int TooFastReplies { get; set; }
        public int? PinEntryMs { get; set; }
        public int? PayxMs { get; set; }
        public int? ProcessingMs { get; set; }

        /// <summary>Full international format (2526xxxxxxxx).</summary>
        public static string FullMsisdn(string msisdn)
        {
            var digits = new string((msisdn ?? "").Where(char.IsDigit).ToArray());
            if (digits.StartsWith("252")) return digits;
            if (digits.StartsWith("0")) digits = digits[1..];
            return digits.Length == 9 ? "252" + digits : digits;
        }
    }

    /// <summary>An SMPP connection state change (row of dbo.SmppConnectionEvents).</summary>
    public class SmppConnectionEvent
    {
        public DateTime AtUtc { get; set; }
        public string Server { get; set; }
        public string PreviousState { get; set; }
        public string CurrentState { get; set; }
        public int ConnectedServers { get; set; }
        public int TotalServers { get; set; }
    }
}
