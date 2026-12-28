using KnowledgeBase.Application.Jobs;
using KnowledgeBase.Domain.Entities;

namespace KnowledgeBase.Application.Abstractions;

public interface IOutboxStore
{
    Task EnqueueAsync(OutboxMessage message, CancellationToken ct);

    Task<IReadOnlyList<OutboxLease>> ClaimBatchAsync(
        DateTimeOffset now,
        TimeSpan leaseDuration,
        int batchSize,
        CancellationToken ct);

    Task<bool> RenewLeaseAsync(
        OutboxLease lease,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken ct);

    Task<bool> MarkPublishedAsync(
        OutboxLease lease,
        DateTimeOffset now,
        CancellationToken ct);

    Task<bool> ScheduleRetryAsync(
        OutboxLease lease,
        DateTimeOffset now,
        string safeError,
        TimeSpan retryDelay,
        CancellationToken ct);
}
