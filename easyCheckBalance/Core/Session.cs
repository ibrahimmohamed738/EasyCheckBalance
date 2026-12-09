//  ---------------------------------------------------------------------------------
//  Copyright © eDahab. All rights reserved.
//  ---------------------------------------------------------------------------------

using easyCheckBalance.Models;

namespace easyCheckBalance.Core
{
    public class Session
    {
        public string MSISDN { get; set; }
        public string CurrentMenu { get; set; }
        public EDahabUserInfo EdahabUser { get; set; }

        // When the last prompt was sent (UTC), used to detect machine-speed replies.
        public DateTime PromptSentUtc { get; set; }

        // Random code the user must type back when challenged.
        public string ChallengeCode { get; set; }

        // A customer who types their PIN at the challenge gets one more try without a strike.
        public bool ChallengeGraceUsed { get; set; }

        // ----- Statistics (dbo.UssdSessions) -----
        public DateTime StartedUtc { get; set; }
        public string EntryCode { get; set; }
        public string Server { get; set; }
        public bool Challenged { get; set; }
        public bool ChallengePassed { get; set; }
        public int TooFastReplies { get; set; }
        public int? PinEntryMs { get; set; }
        public int? PayxMs { get; set; }
    }
}
