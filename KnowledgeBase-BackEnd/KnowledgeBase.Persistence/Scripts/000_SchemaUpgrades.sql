-- KnowledgeHub AI additive schema upgrades for databases created before these tables existed.
-- Idempotent: every statement checks for the object first. Runs before 001_SqlObjects.sql.
-- New databases get the same tables from the EF model (EnsureCreated / migrations), so these are no-ops there.

IF OBJECT_ID(N'core.ProjectAccessRequests', N'U') IS NULL
BEGIN
    CREATE TABLE core.ProjectAccessRequests
    (
        Id                bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ProjectAccessRequests PRIMARY KEY,
        ProjectId         bigint           NOT NULL,
        UserId            uniqueidentifier NOT NULL,
        RequestedRoleCode nvarchar(32)     NOT NULL,
        Message           nvarchar(1000)   NULL,
        Status            nvarchar(20)     NOT NULL,
        CreatedUtc        datetime2(3)     NOT NULL CONSTRAINT DF_ProjectAccessRequests_CreatedUtc DEFAULT (SYSUTCDATETIME()),
        DecidedUtc        datetime2(3)     NULL,
        DecidedByUserId   uniqueidentifier NULL,
        DecisionNote      nvarchar(1000)   NULL,
        Version           rowversion       NOT NULL,
        CONSTRAINT FK_ProjectAccessRequests_Projects_ProjectId FOREIGN KEY (ProjectId) REFERENCES core.Projects (Id),
        CONSTRAINT FK_ProjectAccessRequests_Users_UserId FOREIGN KEY (UserId) REFERENCES auth.Users (Id),
        CONSTRAINT FK_ProjectAccessRequests_ProjectRoles_RequestedRoleCode FOREIGN KEY (RequestedRoleCode) REFERENCES core.ProjectRoles (Code)
    );
    CREATE UNIQUE INDEX UX_ProjectAccessRequests_Pending ON core.ProjectAccessRequests (ProjectId, UserId) WHERE [Status] = 'Pending';
    CREATE INDEX IX_ProjectAccessRequests_Status_ProjectId_CreatedUtc ON core.ProjectAccessRequests (Status, ProjectId, CreatedUtc);
    CREATE INDEX IX_ProjectAccessRequests_UserId_CreatedUtc ON core.ProjectAccessRequests (UserId, CreatedUtc);
END;
GO

-- ASP.NET Core Data Protection key ring, shared by every API instance (cookies, Identity tokens survive restarts
-- and work behind a load balancer). Managed by SqlDataProtectionKeyRepository, not by EF.
IF OBJECT_ID(N'ops.DataProtectionKeys', N'U') IS NULL
BEGIN
    CREATE TABLE ops.DataProtectionKeys
    (
        Id           int IDENTITY(1,1) NOT NULL CONSTRAINT PK_DataProtectionKeys PRIMARY KEY,
        FriendlyName nvarchar(200)  NULL,
        Xml          nvarchar(max)  NOT NULL,
        CreatedUtc   datetime2(3)   NOT NULL CONSTRAINT DF_DataProtectionKeys_CreatedUtc DEFAULT (SYSUTCDATETIME())
    );
    CREATE UNIQUE INDEX UX_DataProtectionKeys_FriendlyName ON ops.DataProtectionKeys (FriendlyName) WHERE FriendlyName IS NOT NULL;
END;
GO
