-- =============================================================================
-- easyCheckBalance (*340#) - SMPP accounts
-- The service connects to EVERY active row at start-up (active-active): if one
-- SMSC goes down, customers keep being served through the other.
-- Changes here take effect after the Windows service is restarted.
-- Safe to run more than once.
-- =============================================================================

IF OBJECT_ID(N'dbo.SmppAccounts', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.SmppAccounts
    (
        Id          INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_SmppAccounts PRIMARY KEY,
        Name        NVARCHAR(50)      NOT NULL,                 -- shown in the log, e.g. SMSC-1
        IPAddress   VARCHAR(50)       NOT NULL,
        Port        INT               NOT NULL,
        Username    VARCHAR(50)       NOT NULL,                 -- SMPP system_id
        Password    NVARCHAR(100)     NOT NULL,
        IsActive    BIT               NOT NULL CONSTRAINT DF_SmppAccounts_IsActive  DEFAULT (1),
        Priority    INT               NOT NULL CONSTRAINT DF_SmppAccounts_Priority  DEFAULT (1),
        CreatedAt   DATETIME2(0)      NOT NULL CONSTRAINT DF_SmppAccounts_CreatedAt DEFAULT (SYSUTCDATETIME()),
        UpdatedAt   DATETIME2(0)      NULL,
        CONSTRAINT UQ_SmppAccounts_Server UNIQUE (IPAddress, Port, Username)
    );
END
GO

MERGE dbo.SmppAccounts AS target
USING (VALUES
    (N'SMSC-1', '10.239.0.70',  5026, 'SC-340', N'SC-320', 1),
    (N'SMSC-2', '10.239.0.214', 5026, 'SC-340', N'SC-320', 2)
) AS source (Name, IPAddress, Port, Username, Password, Priority)
ON target.IPAddress = source.IPAddress AND target.Port = source.Port AND target.Username = source.Username
WHEN MATCHED THEN
    UPDATE SET Name = source.Name, Password = source.Password, Priority = source.Priority,
               IsActive = 1, UpdatedAt = SYSUTCDATETIME()
WHEN NOT MATCHED THEN
    INSERT (Name, IPAddress, Port, Username, Password, Priority)
    VALUES (source.Name, source.IPAddress, source.Port, source.Username, source.Password, source.Priority);
GO

SELECT Id, Name, IPAddress, Port, Username, IsActive, Priority FROM dbo.SmppAccounts ORDER BY Priority, Id;
GO

-- The service login only needs to read this table:
--   GRANT SELECT ON dbo.SmppAccounts TO [EasybalanceUSSDApp_App];
-- Disable a server:  UPDATE dbo.SmppAccounts SET IsActive = 0, UpdatedAt = SYSUTCDATETIME() WHERE Name = N'SMSC-2';
