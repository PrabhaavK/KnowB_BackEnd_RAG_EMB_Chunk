using KnowledgeBase.Domain.Common;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.Exceptions;

namespace KnowledgeBase.Domain.Entities.Operations;

/// <summary>
/// Durable async work (ops.Jobs). Claim/lease/complete transitions are executed as fenced SQL
/// statements by the job store; this entity covers creation and user-initiated transitions.
/// </summary>
public sealed class Job : Entity<long>, IProjectOwned, IHasRowVersion
{
    private Job() { }

    public long ProjectId { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public JobKind Kind { get; private set; }
    public long? DocumentVersionId { get; private set; }
    public long? WorkflowRunId { get; private set; }
    public JobStatus Status { get; private set; }
    public byte ProgressPercent { get; private set; }
    public string? Stage { get; private set; }
    public int AttemptCount { get; private set; }
    public int MaxAttempts { get; private set; }
    public DateTime AvailableUtc { get; private set; }
    public DateTime? LeaseUntilUtc { get; private set; }
    public Guid? LeaseToken { get; private set; }
    public string? WorkerId { get; private set; }
    public string IdempotencyKey { get; private set; } = default!;
    public bool CancelRequested { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? CompletedUtc { get; private set; }
    public string? ErrorCode { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    public static Job ForDocument(long projectId, Guid userId, JobKind kind, long versionId, string idempotencyKey, int maxAttempts, DateTime nowUtc)
    {
        Guard.That(kind is JobKind.Ingest or JobKind.Reindex or JobKind.Cleanup, "Document jobs must be Ingest, Reindex or Cleanup.");
        return Create(projectId, userId, kind, versionId, null, idempotencyKey, maxAttempts, nowUtc);
    }

    public static Job ForWorkflow(long projectId, Guid userId, long runId, string idempotencyKey, int maxAttempts, DateTime nowUtc) =>
        Create(projectId, userId, JobKind.RunWorkflow, null, runId, idempotencyKey, maxAttempts, nowUtc);

    private static Job Create(long projectId, Guid userId, JobKind kind, long? versionId, long? runId, string key, int maxAttempts, DateTime nowUtc)
    {
        Guard.That(maxAttempts is >= 1 and <= 10, "Max attempts must be between 1 and 10.");
        return new Job
        {
            ProjectId = projectId,
            RequestedByUserId = userId,
            Kind = kind,
            DocumentVersionId = versionId,
            WorkflowRunId = runId,
            Status = JobStatus.Pending,
            MaxAttempts = maxAttempts,
            AvailableUtc = nowUtc,
            IdempotencyKey = Guard.Required(key, "Idempotency key", 160),
            CreatedUtc = nowUtc
        };
    }

    public bool IsTerminal => Status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled;

    /// <summary>Pending jobs cancel immediately; running jobs are cancelled cooperatively by the worker.</summary>
    public void RequestCancel(DateTime nowUtc)
    {
        if (IsTerminal) throw new DomainRuleException($"Job is already {Status}.");
        CancelRequested = true;
        if (Status is JobStatus.Pending or JobStatus.RetryScheduled)
        {
            Status = JobStatus.Cancelled;
            CompletedUtc = nowUtc;
        }
    }

    /// <summary>Manual retry of a failed or cancelled job: fresh attempt budget.</summary>
    public void Retry(DateTime nowUtc)
    {
        if (Status is not (JobStatus.Failed or JobStatus.Cancelled))
            throw new DomainRuleException("Only failed or cancelled jobs can be retried.");
        Status = JobStatus.Pending;
        AttemptCount = 0;
        CancelRequested = false;
        AvailableUtc = nowUtc;
        CompletedUtc = null;
        ErrorCode = null;
        ProgressPercent = 0;
        Stage = null;
        LeaseToken = null;
        LeaseUntilUtc = null;
        WorkerId = null;
    }
}

/// <summary>Transactional integration event (ops.OutboxEvents).</summary>
public sealed class OutboxEvent : Entity<long>
{
    private OutboxEvent() { }

    public long ProjectId { get; private set; }
    public string EventType { get; private set; } = default!;
    public string PayloadJson { get; private set; } = "{}";
    public DateTime OccurredUtc { get; private set; }
    public DateTime? PublishedUtc { get; private set; }
    public int Attempts { get; private set; }
    public DateTime AvailableUtc { get; private set; }
    public Guid? LeaseToken { get; private set; }
    public DateTime? LeaseUntilUtc { get; private set; }

    public static OutboxEvent Create(long projectId, string eventType, string payloadJson, DateTime occurredUtc) => new()
    {
        ProjectId = projectId,
        EventType = eventType,
        PayloadJson = payloadJson,
        OccurredUtc = occurredUtc,
        AvailableUtc = occurredUtc
    };
}

/// <summary>Append-only audit trail (ops.AuditLogs). Redacted metadata only.</summary>
public sealed class AuditLog : Entity<long>
{
    private AuditLog() { }

    public long? ProjectId { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string Action { get; private set; } = default!;
    public string EntityType { get; private set; } = default!;
    public string EntityKey { get; private set; } = default!;
    public AuditOutcome Outcome { get; private set; }
    public Guid CorrelationId { get; private set; }
    public DateTime OccurredUtc { get; private set; }
    public string? DetailJson { get; private set; }

    public static AuditLog Record(long? projectId, Guid? actor, string action, string entityType, string entityKey,
        AuditOutcome outcome, Guid correlationId, DateTime nowUtc, string? detailJson) => new()
    {
        ProjectId = projectId,
        ActorUserId = actor,
        Action = Trim(action, 80),
        EntityType = Trim(entityType, 80),
        EntityKey = Trim(entityKey, 120),
        Outcome = outcome,
        CorrelationId = correlationId,
        OccurredUtc = nowUtc,
        DetailJson = detailJson
    };

    private static string Trim(string s, int max) => string.IsNullOrEmpty(s) ? "-" : s.Length > max ? s[..max] : s;
}
