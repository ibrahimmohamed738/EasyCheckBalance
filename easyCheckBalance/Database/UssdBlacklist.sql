-- =============================================================================
-- easyCheckBalance (*340#) - USSD blacklist
-- Numbers in this table (IsActive = 1, not expired) are refused by the service.
-- The service reloads the list every few minutes (AntiAbuse:BlacklistRefreshMinutes),
-- so no restart is needed after adding or removing a number.
-- Safe to run more than once.
-- =============================================================================

IF OBJECT_ID(N'dbo.UssdBlacklist', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.UssdBlacklist
    (
        Id          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_UssdBlacklist PRIMARY KEY,
        Msisdn      VARCHAR(15)       NOT NULL,                -- full format, e.g. 252654445000
        Reason      NVARCHAR(250)     NULL,
        IsActive    BIT               NOT NULL CONSTRAINT DF_UssdBlacklist_IsActive  DEFAULT (1),
        ExpiresAt   DATETIME2(0)      NULL,                    -- NULL = permanent (UTC)
        CreatedAt   DATETIME2(0)      NOT NULL CONSTRAINT DF_UssdBlacklist_CreatedAt DEFAULT (SYSUTCDATETIME()),
        CreatedBy   NVARCHAR(50)      NULL,
        UpdatedAt   DATETIME2(0)      NULL,
        CONSTRAINT UQ_UssdBlacklist_Msisdn UNIQUE (Msisdn)
    );
END
GO

-- Numbers found running auto-clickers on 7 Dec 2026 (one session every ~6 seconds, 24h).
MERGE dbo.UssdBlacklist AS target
USING (VALUES
    ('252654445000', N'Auto-clicker: 5,613 sessions on 2026-12-07'),
    ('252653334333', N'Auto-clicker: 4,714 sessions on 2026-12-07'),
    ('252659993999', N'Auto-clicker: 4,389 sessions on 2026-12-07'),
    ('252659100005', N'Auto-clicker: 4,054 sessions on 2026-12-07'),
    ('252654445444', N'Auto-clicker: 2,837 sessions on 2026-12-07; 800 retries on locked account'),
    ('252656661666', N'Auto-clicker: 2,544 sessions on 2026-12-07'),
    ('252654442120', N'Auto-clicker: 1,990 sessions on 2026-12-07; 106 wrong PINs'),
    ('252654440444', N'Auto-clicker: 1,377 sessions on 2026-12-07')
) AS source (Msisdn, Reason)
ON target.Msisdn = source.Msisdn
WHEN MATCHED THEN
    UPDATE SET IsActive = 1, Reason = source.Reason, UpdatedAt = SYSUTCDATETIME()
WHEN NOT MATCHED THEN
    INSERT (Msisdn, Reason, CreatedBy) VALUES (source.Msisdn, source.Reason, N'system');
GO

SELECT Id, Msisdn, Reason, IsActive, ExpiresAt, CreatedAt FROM dbo.UssdBlacklist ORDER BY Id;
GO

-- Useful commands:
--   Unblock:    UPDATE dbo.UssdBlacklist SET IsActive = 0, UpdatedAt = SYSUTCDATETIME() WHERE Msisdn = '252654445000';
--   Add:        INSERT dbo.UssdBlacklist (Msisdn, Reason, CreatedBy) VALUES ('2526XXXXXXXX', N'reason', N'your name');
--   Temporary:  INSERT dbo.UssdBlacklist (Msisdn, Reason, ExpiresAt) VALUES ('2526XXXXXXXX', N'reason', DATEADD(DAY, 7, SYSUTCDATETIME()));
