using KnowledgeBase.Application.Jobs;
using KnowledgeBase.Domain.Entities;
using KnowledgeBase.Domain.Enums;

namespace KnowledgeBase.Application.Abstractions;

public interface IJobStore
{
    Task EnqueueAsync(BackgroundJob job, CancellationToken ct);

    Task<JobLease?> ClaimNextAsync(
        DateTimeOffset now,
        TimeSpan leaseDuration,
        int maxAttempts,
        CancellationToken ct);

    Task<bool> RenewLeaseAsync(
        JobLease lease,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken ct);

    Task<bool> CompleteAsync(JobLease lease, DateTimeOffset now, CancellationToken ct);

    Task<bool> FailAsync(
        JobLease lease,
        DateTimeOffset now,
        string safeError,
        bool isTransient,
        int maxAttempts,
        TimeSpan retryDelay,
        CancellationToken ct);

    Task<bool> ReportProgressAsync(
        JobLease lease,
        DateTimeOffset now,
        int progressPercent,
        CancellationToken ct);

    Task<bool> RetryAsync(Guid jobId, DateTimeOffset now, CancellationToken ct);

    Task<bool> CancelAsync(Guid jobId, DateTimeOffset now, CancellationToken ct);

    Task<IReadOnlyList<BackgroundJob>> ListAsync(
        BackgroundJobStatus? status,
        Guid? projectId,
        int skip,
        int take,
        CancellationToken ct);

    Task<BackgroundJob?> GetAsync(Guid jobId, CancellationToken ct);

    Task<Guid?> GetProjectIdAsync(Guid jobId, CancellationToken ct);
}
