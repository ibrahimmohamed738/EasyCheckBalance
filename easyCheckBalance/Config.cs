//  ---------------------------------------------------------------------------------
//  Copyright © eDahab. All rights reserved.
//  ---------------------------------------------------------------------------------

using easyCheckBalance.Models;

namespace easyCheckBalance
{
    public class Config
    {
        public string IPAddress { get; set; }

        public int Port { get; set; }

        public string Username { get; set; }

        public string Password { get; set; }

        public string ShortCode { get; set; }

        public string AllowList { get; set; }

        public bool IsLimited { get; set; }
        public string EDahabApiUrl { get; set; }
        public string BalanceApiUrl { get; set; }

        public ApiAuthConfig ApiAuth { get; set; }

        public string PayxApiUrl { get; set; }
        public string PayxApiKey { get; set; }
        public string PayxApiSecret { get; set; }

        // Max seconds to wait for the PayX API before telling the customer the service is unavailable.
        public int PayxTimeoutSeconds { get; set; } = 8;

        public AntiAbuseConfig AntiAbuse { get; set; } = new();

        public StatisticsConfig Statistics { get; set; } = new();


    }
}