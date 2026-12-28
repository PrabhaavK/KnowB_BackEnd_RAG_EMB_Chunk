using KnowledgeBase.Domain.Enums;

namespace KnowledgeBase.Application.Abstractions.Persistence;

/// <summary>Lease-fenced job queue over ops.Jobs. All transitions after claim require the lease token.</summary>
public interface IJobStore
{
    Task<ClaimedJob?> ClaimNextAsync(string workerId, int leaseSeconds, CancellationToken ct);

    /// <summary>Renews the lease and persists progress. Returns null if the lease was lost (stale worker).</summary>
    Task<LeaseStatus?> RenewAsync(long jobId, Guid leaseToken, int leaseSeconds, byte progressPercent, string? stage, CancellationToken ct);

    Task<bool> CompleteAsync(long jobId, Guid leaseToken, CancellationToken ct);

    Task<bool> FailAsync(long jobId, Guid leaseToken, string errorCode, DateTime? retryAtUtc, CancellationToken ct);

    Task<bool> MarkCancelledAsync(long jobId, Guid leaseToken, CancellationToken ct);

    /// <summary>Requeue or fail Running jobs whose lease expired (crash recovery).</summary>
    Task<int> RecoverExpiredAsync(CancellationToken ct);
}

public sealed record ClaimedJob(long Id, long ProjectId, JobKind Kind, long? DocumentVersionId, long? WorkflowRunId,
    Guid LeaseToken, int AttemptCount, int MaxAttempts, Guid RequestedByUserId);

public sealed record LeaseStatus(bool CancelRequested);

/// <summary>Dapper read models for dashboards and reports. Every query is scoped to authorized projects.</summary>
public interface IReportQueries
{
    Task<IReadOnlyList<ProjectReadinessRow>> GetProjectReadinessAsync(IReadOnlyCollection<long> projectIds, CancellationToken ct);
    Task<IReadOnlyList<DailyCountRow>> GetDailyQuestionsAsync(long projectId, DateTime fromUtc, CancellationToken ct);
    Task<IReadOnlyList<AssessmentOutcomeRow>> GetAssessmentOutcomesAsync(long projectId, DateTime fromUtc, CancellationToken ct);
    Task<IReadOnlyList<JobHealthRow>> GetJobHealthAsync(IReadOnlyCollection<long>? projectIds, CancellationToken ct);
}

public sealed record ProjectReadinessRow(long ProjectId, int TotalDocuments, int ReadyDocuments, int FailedDocuments,
    int CompletedKtSessions, int OpenGaps, int ResolvedGaps, int ActiveMembers);

public sealed record DailyCountRow(DateTime Day, int Count);

public sealed record AssessmentOutcomeRow(long AssessmentId, string Title, int Attempts, decimal? AverageScore, int Passed);

public sealed record JobHealthRow(long ProjectId, string Status, int Count, DateTime? OldestCreatedUtc);
