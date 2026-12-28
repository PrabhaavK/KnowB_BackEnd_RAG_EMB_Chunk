-- KnowledgeHub AI programmable objects. Idempotent (CREATE OR ALTER); applied after migrations/EnsureCreated.
-- Batches are separated by lines containing only GO.

-- Atomic queue claim for READ COMMITTED with RCSI OFF. Fencing token = LeaseToken.
CREATE OR ALTER PROCEDURE ops.usp_ClaimNextJob
    @WorkerId nvarchar(100),
    @LeaseSeconds int = 60
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    DECLARE @Now datetime2(3) = SYSUTCDATETIME(), @Token uniqueidentifier = NEWID();

    ;WITH candidate AS (
        SELECT TOP (1) *
        FROM ops.Jobs WITH (UPDLOCK, READPAST, ROWLOCK)
        WHERE Status IN ('Pending', 'RetryScheduled')
          AND AvailableUtc <= @Now
          AND AttemptCount < MaxAttempts
          AND CancelRequested = 0
        ORDER BY AvailableUtc, Id
    )
    UPDATE candidate
       SET Status = 'Running',
           AttemptCount = AttemptCount + 1,
           WorkerId = @WorkerId,
           LeaseToken = @Token,
           LeaseUntilUtc = DATEADD(second, @LeaseSeconds, @Now),
           ErrorCode = NULL
    OUTPUT inserted.Id, inserted.ProjectId, inserted.Kind, inserted.DocumentVersionId, inserted.WorkflowRunId,
           inserted.LeaseToken, inserted.AttemptCount, inserted.MaxAttempts, inserted.RequestedByUserId;
END;
GO

-- Requeue or close Running jobs whose lease expired (worker crash / restart recovery).
CREATE OR ALTER PROCEDURE ops.usp_RecoverExpiredJobs
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @Now datetime2(3) = SYSUTCDATETIME();
    UPDATE ops.Jobs
       SET Status = CASE WHEN CancelRequested = 1 THEN 'Cancelled'
                         WHEN AttemptCount >= MaxAttempts THEN 'Failed'
                         ELSE 'RetryScheduled' END,
           ErrorCode = CASE WHEN CancelRequested = 0 AND AttemptCount >= MaxAttempts THEN 'lease_expired' ELSE ErrorCode END,
           CompletedUtc = CASE WHEN CancelRequested = 1 OR AttemptCount >= MaxAttempts THEN @Now ELSE NULL END,
           AvailableUtc = @Now,
           LeaseToken = NULL,
           LeaseUntilUtc = NULL,
           WorkerId = NULL
     WHERE Status = 'Running' AND LeaseUntilUtc < @Now;
    SELECT @@ROWCOUNT AS Recovered;
END;
GO

-- Privileged, bounded retention purge (run by an operator / scheduler after retention approval).
CREATE OR ALTER PROCEDURE ops.usp_PurgeExpiredAudit
    @RetentionDays int = 365,
    @BatchSize int = 5000
AS
BEGIN
    SET NOCOUNT ON;
    DELETE TOP (@BatchSize) FROM ops.AuditLogs
     WHERE OccurredUtc < DATEADD(day, -@RetentionDays, SYSUTCDATETIME());
    SELECT @@ROWCOUNT AS Deleted;
END;
GO

CREATE OR ALTER VIEW core.vw_ProjectReadiness
AS
SELECT p.Id AS ProjectId,
       ISNULL(d.TotalDocuments, 0) AS TotalDocuments,
       ISNULL(d.ReadyDocuments, 0) AS ReadyDocuments,
       ISNULL(d.FailedDocuments, 0) AS FailedDocuments,
       ISNULL(k.CompletedKtSessions, 0) AS CompletedKtSessions,
       ISNULL(g.OpenGaps, 0) AS OpenGaps,
       ISNULL(g.ResolvedGaps, 0) AS ResolvedGaps,
       ISNULL(m.ActiveMembers, 0) AS ActiveMembers
FROM core.Projects p
LEFT JOIN (
    SELECT x.ProjectId, COUNT(*) AS TotalDocuments, SUM(x.IsReady) AS ReadyDocuments, SUM(x.IsFailed) AS FailedDocuments
    FROM (
        SELECT doc.ProjectId,
               CASE WHEN pub.Id IS NOT NULL THEN 1 ELSE 0 END AS IsReady,
               CASE WHEN lat.Status = 'Failed' THEN 1 ELSE 0 END AS IsFailed
        FROM kb.Documents doc
        OUTER APPLY (SELECT TOP (1) v.Id FROM kb.DocumentVersions v WHERE v.DocumentId = doc.Id AND v.IsPublished = 1) pub
        OUTER APPLY (SELECT TOP (1) v.Status FROM kb.DocumentVersions v WHERE v.DocumentId = doc.Id ORDER BY v.VersionNo DESC) lat
        WHERE doc.IsRevoked = 0 AND doc.Category NOT IN ('Generated', 'Transcript')
    ) x
    GROUP BY x.ProjectId
) d ON d.ProjectId = p.Id
LEFT JOIN (SELECT ProjectId, COUNT(*) AS CompletedKtSessions FROM kt.Sessions WHERE Status = 'Completed' GROUP BY ProjectId) k ON k.ProjectId = p.Id
LEFT JOIN (
    SELECT ProjectId,
           SUM(CASE WHEN Status IN ('Open', 'InProgress') THEN 1 ELSE 0 END) AS OpenGaps,
           SUM(CASE WHEN Status = 'Resolved' THEN 1 ELSE 0 END) AS ResolvedGaps
    FROM ai.KnowledgeGaps GROUP BY ProjectId
) g ON g.ProjectId = p.Id
LEFT JOIN (SELECT ProjectId, COUNT(*) AS ActiveMembers FROM core.ProjectMembers WHERE IsActive = 1 GROUP BY ProjectId) m ON m.ProjectId = p.Id;
GO

CREATE OR ALTER VIEW learn.vw_OnboardingProgress
AS
SELECT pl.Id AS PlanId, pl.ProjectId, pl.AssignedUserId, pl.Status,
       COUNT(t.Id) AS TotalTasks,
       SUM(CASE WHEN t.CompletedUtc IS NOT NULL THEN 1 ELSE 0 END) AS CompletedTasks,
       CASE WHEN COUNT(t.Id) = 0 THEN 0
            ELSE CAST(ROUND(100.0 * SUM(CASE WHEN t.CompletedUtc IS NOT NULL THEN 1 ELSE 0 END) / COUNT(t.Id), 0) AS int) END AS CompletionPercent
FROM learn.OnboardingPlans pl
LEFT JOIN learn.OnboardingTasks t ON t.PlanId = pl.Id
GROUP BY pl.Id, pl.ProjectId, pl.AssignedUserId, pl.Status;
GO

CREATE OR ALTER VIEW ops.vw_JobHealth
AS
SELECT ProjectId, Status, COUNT(*) AS [Count], MIN(CreatedUtc) AS OldestCreatedUtc
FROM ops.Jobs
GROUP BY ProjectId, Status;
GO
