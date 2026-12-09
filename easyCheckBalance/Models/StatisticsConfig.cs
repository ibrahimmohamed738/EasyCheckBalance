//  ---------------------------------------------------------------------------------
//  Copyright © eDahab. All rights reserved.
//  ---------------------------------------------------------------------------------

namespace easyCheckBalance.Models
{
    /// <summary>Settings for KPI/statistics recording (dbo.UssdSessions, dbo.SmppConnectionEvents).</summary>
    public class StatisticsConfig
    {
        // Write session records to SQL Server (ConnectionStrings:UssdDb). Seq events are written either way.
        public bool Enabled { get; set; } = true;

        // A session whose prompt got no reply within this time is recorded as "Abandoned".
        public int SessionTimeoutSeconds { get; set; } = 120;

        // Records older than this are deleted once a day.
        public int RetentionMonths { get; set; } = 12;

        // How often buffered records are written to the database.
        public int FlushSeconds { get; set; } = 5;
    }
}
