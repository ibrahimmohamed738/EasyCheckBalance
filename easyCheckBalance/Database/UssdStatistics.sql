-- =============================================================================
-- easyCheckBalance (*340#) - statistics tables and KPI views
-- Run once on the EasybalanceUSSDApp database. Safe to run again (views are recreated).
--
-- Times are stored in UTC (StartedAt). Local* columns and all views use Somalia time (UTC+3).
-- The service writes one row per USSD session and deletes rows older than 12 months
-- (Statistics:RetentionMonths). No PINs or balances are stored.
-- =============================================================================

-- ---------------------------------------------------------------------------
-- Tables
-- ---------------------------------------------------------------------------
IF OBJECT_ID(N'dbo.UssdSessions', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.UssdSessions
    (
        Id              BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_UssdSessions PRIMARY KEY,
        StartedAt       DATETIME2(3)  NOT NULL,          -- UTC
        EndedAt         DATETIME2(3)  NOT NULL,          -- UTC
        Msisdn          VARCHAR(15)   NOT NULL,          -- 2526xxxxxxxx
        EntryCode       VARCHAR(20)   NULL,              -- *340# or *340*1#
        Server          VARCHAR(60)   NULL,              -- SMPP server, e.g. SMSC-1 (10.239.0.70:5026)
        Outcome         VARCHAR(30)   NOT NULL,          -- BalanceShown, WrongPin, Abandoned, ...
        Detail          NVARCHAR(200) NULL,
        Challenged      BIT           NOT NULL CONSTRAINT DF_UssdSessions_Challenged DEFAULT (0),
        ChallengePassed BIT           NOT NULL CONSTRAINT DF_UssdSessions_ChallengePassed DEFAULT (0),
        TooFastReplies  INT           NOT NULL CONSTRAINT DF_UssdSessions_TooFast DEFAULT (0),
        PinEntryMs      INT           NULL,              -- time the customer took to enter the PIN
        PayxMs          INT           NULL,              -- PayX balance API time
        ProcessingMs    INT           NULL,              -- time inside this service for the last message
        LocalDate       AS CAST(DATEADD(HOUR, 3, StartedAt) AS DATE) PERSISTED,
        LocalHour       AS DATEPART(HOUR, DATEADD(HOUR, 3, StartedAt)) PERSISTED
    );

    CREATE INDEX IX_UssdSessions_LocalDate ON dbo.UssdSessions (LocalDate, LocalHour)
        INCLUDE (Outcome, Server, EntryCode, Msisdn, Challenged, ChallengePassed, PinEntryMs, PayxMs, ProcessingMs);
    CREATE INDEX IX_UssdSessions_Msisdn ON dbo.UssdSessions (Msisdn, StartedAt) INCLUDE (Outcome);
    CREATE INDEX IX_UssdSessions_StartedAt ON dbo.UssdSessions (StartedAt);
END
GO

IF OBJECT_ID(N'dbo.SmppConnectionEvents', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SmppConnectionEvents
    (
        Id                BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SmppConnectionEvents PRIMARY KEY,
        At                DATETIME2(3) NOT NULL,         -- UTC
        Server            VARCHAR(60)  NOT NULL,
        PreviousState     VARCHAR(20)  NOT NULL,
        CurrentState      VARCHAR(20)  NOT NULL,         -- Closed / Connecting / Connected
        ConnectedServers  INT          NOT NULL,
        TotalServers      INT          NOT NULL,
        LocalAt           AS DATEADD(HOUR, 3, At) PERSISTED
    );

    CREATE INDEX IX_SmppConnectionEvents_At ON dbo.SmppConnectionEvents (At);
END
GO

-- Permissions for the service login (insert rows, delete old rows, read the views):
--   GRANT INSERT, SELECT, DELETE ON dbo.UssdSessions TO [EasybalanceUSSDApp_App];
--   GRANT INSERT, SELECT, DELETE ON dbo.SmppConnectionEvents TO [EasybalanceUSSDApp_App];

-- ---------------------------------------------------------------------------
-- Views (filter them with WHERE LocalDate / [Date] ... for speed)
-- ---------------------------------------------------------------------------

-- Daily KPIs: traffic, outcomes, success rate, guard activity, PayX time.
CREATE OR ALTER VIEW dbo.vw_KpiDaily AS
SELECT
    LocalDate                                                        AS [Date],
    COUNT(*)                                                         AS Sessions,
    COUNT(DISTINCT Msisdn)                                           AS UniqueCustomers,
    SUM(CASE WHEN Outcome = 'BalanceShown'    THEN 1 ELSE 0 END)     AS BalancesShown,
    CAST(100.0 * SUM(CASE WHEN Outcome = 'BalanceShown' THEN 1 ELSE 0 END)
         / NULLIF(SUM(CASE WHEN Outcome NOT IN ('Blocked','Blacklisted','Maintenance','InvalidRequest') THEN 1 ELSE 0 END), 0)
         AS DECIMAL(5,2))                                            AS SuccessRatePct,      -- of genuine attempts
    SUM(CASE WHEN Outcome = 'WrongPin'        THEN 1 ELSE 0 END)     AS WrongPin,
    SUM(CASE WHEN Outcome = 'PinLastAttempt'  THEN 1 ELSE 0 END)     AS PinLastAttempt,
    SUM(CASE WHEN Outcome = 'AccountLocked'   THEN 1 ELSE 0 END)     AS AccountLocked,
    SUM(CASE WHEN Outcome = 'FirstLogin'      THEN 1 ELSE 0 END)     AS FirstLogin,
    SUM(CASE WHEN Outcome = 'NotRegistered'   THEN 1 ELSE 0 END)     AS NotRegistered,
    SUM(CASE WHEN Outcome = 'PayxUnavailable' THEN 1 ELSE 0 END)     AS PayxUnavailable,
    SUM(CASE WHEN Outcome = 'Abandoned'       THEN 1 ELSE 0 END)     AS Abandoned,
    SUM(CASE WHEN Outcome = 'InvalidRequest'  THEN 1 ELSE 0 END)     AS InvalidRequest,
    SUM(CASE WHEN Outcome = 'Blocked'         THEN 1 ELSE 0 END)     AS Blocked,
    SUM(CASE WHEN Outcome = 'Blacklisted'     THEN 1 ELSE 0 END)     AS Blacklisted,
    SUM(CASE WHEN Challenged = 1              THEN 1 ELSE 0 END)     AS Challenged,
    SUM(CASE WHEN ChallengePassed = 1         THEN 1 ELSE 0 END)     AS ChallengesPassed,
    SUM(CASE WHEN Outcome = 'ChallengeFailed' THEN 1 ELSE 0 END)     AS ChallengesFailed,
    SUM(CASE WHEN Outcome = 'Error'           THEN 1 ELSE 0 END)     AS Errors,
    SUM(CASE WHEN EntryCode = '*340#'         THEN 1 ELSE 0 END)     AS ViaShortCode,        -- *340#
    SUM(CASE WHEN EntryCode = '*340*1#'       THEN 1 ELSE 0 END)     AS ViaMenuCode,         -- *340*1#
    AVG(CAST(PayxMs AS BIGINT))                                      AS PayxAvgMs,
    MAX(PayxMs)                                                      AS PayxMaxMs,
    AVG(CAST(PinEntryMs AS BIGINT))                                  AS PinEntryAvgMs,
    AVG(CAST(ProcessingMs AS BIGINT))                                AS ProcessingAvgMs,
    SUM(CASE WHEN Outcome = 'BalanceShown'    THEN 1 ELSE 0 END)     AS AdImpressions        -- every balance carries the *101# ad
FROM dbo.UssdSessions
GROUP BY LocalDate;
GO

-- Hourly traffic and outcomes per day (peak hours).
CREATE OR ALTER VIEW dbo.vw_KpiHourly AS
SELECT
    LocalDate                                                        AS [Date],
    LocalHour                                                        AS [Hour],
    COUNT(*)                                                         AS Sessions,
    COUNT(DISTINCT Msisdn)                                           AS UniqueCustomers,
    SUM(CASE WHEN Outcome = 'BalanceShown'    THEN 1 ELSE 0 END)     AS BalancesShown,
    SUM(CASE WHEN Outcome = 'PayxUnavailable' THEN 1 ELSE 0 END)     AS PayxUnavailable,
    SUM(CASE WHEN Outcome IN ('Blocked','Blacklisted') THEN 1 ELSE 0 END) AS BlockedOrBlacklisted,
    SUM(CASE WHEN Outcome = 'Abandoned'       THEN 1 ELSE 0 END)     AS Abandoned,
    AVG(CAST(PayxMs AS BIGINT))                                      AS PayxAvgMs
FROM dbo.UssdSessions
GROUP BY LocalDate, LocalHour;
GO

-- Outcome breakdown per day with percentage.
CREATE OR ALTER VIEW dbo.vw_KpiOutcomes AS
SELECT
    LocalDate AS [Date],
    Outcome,
    COUNT(*)  AS Sessions,
    CAST(100.0 * COUNT(*) / SUM(COUNT(*)) OVER (PARTITION BY LocalDate) AS DECIMAL(5,2)) AS Pct
FROM dbo.UssdSessions
GROUP BY LocalDate, Outcome;
GO

-- Traffic and success per SMPP server per day.
CREATE OR ALTER VIEW dbo.vw_KpiByServer AS
SELECT
    LocalDate AS [Date],
    ISNULL(Server, '(unknown)') AS Server,
    COUNT(*)  AS Sessions,
    SUM(CASE WHEN Outcome = 'BalanceShown' THEN 1 ELSE 0 END) AS BalancesShown,
    CAST(100.0 * COUNT(*) / SUM(COUNT(*)) OVER (PARTITION BY LocalDate) AS DECIMAL(5,2)) AS TrafficPct
FROM dbo.UssdSessions
GROUP BY LocalDate, Server;
GO

-- Response time percentiles per day (sessions that reached PayX).
CREATE OR ALTER VIEW dbo.vw_KpiLatencyDaily AS
SELECT DISTINCT
    LocalDate AS [Date],
    COUNT(*) OVER (PARTITION BY LocalDate) AS PayxCalls,
    PERCENTILE_CONT(0.50) WITHIN GROUP (ORDER BY PayxMs)     OVER (PARTITION BY LocalDate) AS PayxP50Ms,
    PERCENTILE_CONT(0.95) WITHIN GROUP (ORDER BY PayxMs)     OVER (PARTITION BY LocalDate) AS PayxP95Ms,
    PERCENTILE_CONT(0.99) WITHIN GROUP (ORDER BY PayxMs)     OVER (PARTITION BY LocalDate) AS PayxP99Ms,
    PERCENTILE_CONT(0.50) WITHIN GROUP (ORDER BY PinEntryMs) OVER (PARTITION BY LocalDate) AS PinEntryP50Ms,
    PERCENTILE_CONT(0.95) WITHIN GROUP (ORDER BY PinEntryMs) OVER (PARTITION BY LocalDate) AS PinEntryP95Ms,
    PERCENTILE_CONT(0.95) WITHIN GROUP (ORDER BY ProcessingMs) OVER (PARTITION BY LocalDate) AS ProcessingP95Ms
FROM dbo.UssdSessions
WHERE PayxMs IS NOT NULL;
GO

-- Auto-clicker guard per day.
CREATE OR ALTER VIEW dbo.vw_KpiSecurityDaily AS
SELECT
    LocalDate AS [Date],
    SUM(CASE WHEN Challenged = 1 THEN 1 ELSE 0 END)                       AS Challenged,
    SUM(CASE WHEN ChallengePassed = 1 THEN 1 ELSE 0 END)                  AS ChallengesPassed,
    CAST(100.0 * SUM(CASE WHEN ChallengePassed = 1 THEN 1 ELSE 0 END)
         / NULLIF(SUM(CASE WHEN Challenged = 1 THEN 1 ELSE 0 END), 0) AS DECIMAL(5,2)) AS ChallengePassRatePct,
    SUM(TooFastReplies)                                                   AS TooFastReplies,
    SUM(CASE WHEN Outcome = 'Blocked' THEN 1 ELSE 0 END)                  AS BlockedSessions,
    COUNT(DISTINCT CASE WHEN Outcome = 'Blocked' THEN Msisdn END)         AS BlockedNumbers,
    SUM(CASE WHEN Outcome = 'Blacklisted' THEN 1 ELSE 0 END)              AS BlacklistedSessions,
    COUNT(DISTINCT CASE WHEN Outcome = 'Blacklisted' THEN Msisdn END)     AS BlacklistedNumbers
FROM dbo.UssdSessions
GROUP BY LocalDate;
GO

-- SMPP connection drops and how long each server was down.
CREATE OR ALTER VIEW dbo.vw_SmppDowntime AS
SELECT
    Server,
    LocalAt                                    AS WentDownAt,
    NextConnectedAt                            AS CameBackAt,
    DATEDIFF(SECOND, LocalAt, NextConnectedAt) AS DownSeconds,
    ConnectedServers                           AS ServersStillConnected
FROM (
    SELECT e.Server, e.LocalAt, e.ConnectedServers, e.PreviousState, e.CurrentState,
           (SELECT MIN(n.LocalAt) FROM dbo.SmppConnectionEvents n
             WHERE n.Server = e.Server AND n.At > e.At AND n.CurrentState = 'Connected') AS NextConnectedAt
    FROM dbo.SmppConnectionEvents e
    WHERE e.PreviousState = 'Connected' AND e.CurrentState = 'Closed'
) d;
GO
