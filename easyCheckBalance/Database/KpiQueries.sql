-- =============================================================================
-- easyCheckBalance (*340#) - ready-made KPI queries (Somalia time)
-- Change the dates at the top of each query as needed.
-- =============================================================================

-- 1. Today at a glance
SELECT * FROM dbo.vw_KpiDaily WHERE [Date] = CAST(DATEADD(HOUR, 3, SYSUTCDATETIME()) AS DATE);

-- 2. Last 30 days trend
SELECT * FROM dbo.vw_KpiDaily
WHERE [Date] >= DATEADD(DAY, -30, CAST(DATEADD(HOUR, 3, SYSUTCDATETIME()) AS DATE))
ORDER BY [Date];

-- 3. Monthly summary (last 12 months)
SELECT FORMAT([Date], 'yyyy-MM') AS [Month],
       SUM(Sessions) AS Sessions, SUM(BalancesShown) AS BalancesShown,
       CAST(100.0 * SUM(BalancesShown) / NULLIF(SUM(Sessions), 0) AS DECIMAL(5,2)) AS BalancePct,
       SUM(PayxUnavailable) AS PayxUnavailable, SUM(Blocked) AS Blocked, SUM(Blacklisted) AS Blacklisted,
       SUM(AdImpressions) AS AdImpressions
FROM dbo.vw_KpiDaily
GROUP BY FORMAT([Date], 'yyyy-MM')
ORDER BY [Month];

-- 4. Monthly active customers (unique numbers per month)
SELECT FORMAT(LocalDate, 'yyyy-MM') AS [Month], COUNT(DISTINCT Msisdn) AS ActiveCustomers
FROM dbo.UssdSessions
GROUP BY FORMAT(LocalDate, 'yyyy-MM')
ORDER BY [Month];

-- 5. Peak hours today
SELECT [Hour], Sessions, BalancesShown, PayxUnavailable, BlockedOrBlacklisted, Abandoned, PayxAvgMs
FROM dbo.vw_KpiHourly
WHERE [Date] = CAST(DATEADD(HOUR, 3, SYSUTCDATETIME()) AS DATE)
ORDER BY [Hour];

-- 6. Outcome breakdown today
SELECT Outcome, Sessions, Pct FROM dbo.vw_KpiOutcomes
WHERE [Date] = CAST(DATEADD(HOUR, 3, SYSUTCDATETIME()) AS DATE)
ORDER BY Sessions DESC;

-- 7. Traffic per SMPP server (last 7 days)
SELECT * FROM dbo.vw_KpiByServer
WHERE [Date] >= DATEADD(DAY, -7, CAST(DATEADD(HOUR, 3, SYSUTCDATETIME()) AS DATE))
ORDER BY [Date], Server;

-- 8. Response times (last 7 days)
SELECT * FROM dbo.vw_KpiLatencyDaily
WHERE [Date] >= DATEADD(DAY, -7, CAST(DATEADD(HOUR, 3, SYSUTCDATETIME()) AS DATE))
ORDER BY [Date];

-- 9. Security / auto-clicker guard (last 7 days)
SELECT * FROM dbo.vw_KpiSecurityDaily
WHERE [Date] >= DATEADD(DAY, -7, CAST(DATEADD(HOUR, 3, SYSUTCDATETIME()) AS DATE))
ORDER BY [Date];

-- 10. Top 20 busiest numbers today (new bots show up here)
SELECT TOP 20 Msisdn,
       COUNT(*) AS Sessions,
       SUM(CASE WHEN Outcome = 'BalanceShown' THEN 1 ELSE 0 END) AS BalancesShown,
       SUM(CASE WHEN Outcome IN ('Blocked','Blacklisted') THEN 1 ELSE 0 END) AS Refused,
       MIN(DATEADD(HOUR, 3, StartedAt)) AS FirstSeen, MAX(DATEADD(HOUR, 3, StartedAt)) AS LastSeen
FROM dbo.UssdSessions
WHERE LocalDate = CAST(DATEADD(HOUR, 3, SYSUTCDATETIME()) AS DATE)
GROUP BY Msisdn
ORDER BY Sessions DESC;

-- 11. Possible new bots: more than 30 sessions in any single hour today, not yet blacklisted
SELECT s.Msisdn, s.LocalHour AS [Hour], COUNT(*) AS Sessions
FROM dbo.UssdSessions s
WHERE s.LocalDate = CAST(DATEADD(HOUR, 3, SYSUTCDATETIME()) AS DATE)
  AND NOT EXISTS (SELECT 1 FROM dbo.UssdBlacklist b WHERE b.Msisdn = s.Msisdn AND b.IsActive = 1)
GROUP BY s.Msisdn, s.LocalHour
HAVING COUNT(*) > 30
ORDER BY Sessions DESC;

-- 12. One customer's history (last 7 days)
DECLARE @msisdn VARCHAR(15) = '252654445000';
SELECT DATEADD(HOUR, 3, StartedAt) AS StartedAt, EntryCode, Server, Outcome, Detail,
       Challenged, ChallengePassed, PinEntryMs, PayxMs
FROM dbo.UssdSessions
WHERE Msisdn = @msisdn AND StartedAt >= DATEADD(DAY, -7, SYSUTCDATETIME())
ORDER BY StartedAt DESC;

-- 13. PayX outages: hours with more than 5% PayX failures (last 7 days)
SELECT [Date], [Hour], Sessions, PayxUnavailable,
       CAST(100.0 * PayxUnavailable / NULLIF(Sessions, 0) AS DECIMAL(5,2)) AS FailurePct
FROM dbo.vw_KpiHourly
WHERE [Date] >= DATEADD(DAY, -7, CAST(DATEADD(HOUR, 3, SYSUTCDATETIME()) AS DATE))
  AND PayxUnavailable > 0.05 * Sessions
ORDER BY [Date], [Hour];

-- 14. SMPP downtime (last 30 days)
SELECT * FROM dbo.vw_SmppDowntime
WHERE WentDownAt >= DATEADD(DAY, -30, DATEADD(HOUR, 3, SYSUTCDATETIME()))
ORDER BY WentDownAt DESC;

-- 15. SMPP availability per server (last 30 days)
SELECT Server, COUNT(*) AS Drops, SUM(ISNULL(DownSeconds, 0)) AS TotalDownSeconds,
       CAST(100.0 - 100.0 * SUM(ISNULL(DownSeconds, 0)) / (30 * 86400.0) AS DECIMAL(6,3)) AS AvailabilityPct
FROM dbo.vw_SmppDowntime
WHERE WentDownAt >= DATEADD(DAY, -30, DATEADD(HOUR, 3, SYSUTCDATETIME()))
GROUP BY Server;

-- 16. Repeat usage: how many times customers checked their balance this month
SELECT Checks, COUNT(*) AS Customers
FROM (SELECT Msisdn, COUNT(*) AS Checks FROM dbo.UssdSessions
      WHERE LocalDate >= DATEFROMPARTS(YEAR(DATEADD(HOUR, 3, SYSUTCDATETIME())), MONTH(DATEADD(HOUR, 3, SYSUTCDATETIME())), 1)
        AND Outcome = 'BalanceShown'
      GROUP BY Msisdn) c
GROUP BY Checks
ORDER BY Checks;
