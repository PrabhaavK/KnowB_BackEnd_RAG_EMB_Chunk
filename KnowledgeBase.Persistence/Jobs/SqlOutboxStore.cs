using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Application.Jobs;
using KnowledgeBase.Domain.Entities;
using KnowledgeBase.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Persistence.Jobs;

public sealed class SqlOutboxStore(ApplicationDbContext dbContext) : IOutboxStore
{
    public async Task EnqueueAsync(OutboxMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (string.IsNullOrWhiteSpace(message.EventType))
        {
            throw new ArgumentException("An event type is required.", nameof(message));
        }

        await dbContext.OutboxMessages.AddAsync(message, ct);
        await dbContext.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<OutboxLease>> ClaimBatchAsync(
        DateTimeOffset now,
        TimeSpan leaseDuration,
        int batchSize,
        CancellationToken ct)
    {
        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration));
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        if (batchSize > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize), "A maximum of 1000 messages may be claimed.");
        }

        var candidates = await dbContext.OutboxMessages
            .AsNoTracking()
            .Where(message => message.PublishedAtUtc == null
                && message.AvailableAtUtc <= now
                && (message.LeaseToken == null
                    || message.LeaseExpiresAtUtc == null
                    || message.LeaseExpiresAtUtc <= now))
            .OrderBy(message => message.AvailableAtUtc)
            .ThenBy(message => message.OccurredAtUtc)
            .Take(batchSize * 3)
            .Select(message => new
            {
                message.Id,
                message.EventType,
                message.Payload,
                message.OccurredAtUtc,
                message.AttemptCount
            })
            .ToListAsync(ct);

        var leases = new List<OutboxLease>(batchSize);
        foreach (var candidate in candidates)
        {
            var token = Guid.NewGuid();
            var expiresAt = now.Add(leaseDuration);
            var updated = await dbContext.OutboxMessages
                .Where(message => message.Id == candidate.Id
                    && message.PublishedAtUtc == null
                    && message.AvailableAtUtc <= now
                    && (message.LeaseToken == null
                        || message.LeaseExpiresAtUtc == null
                        || message.LeaseExpiresAtUtc <= now))
                .ExecuteUpdateAsync(updates => updates
                    .SetProperty(message => message.LeaseToken, token)
                    .SetProperty(message => message.LeaseExpiresAtUtc, expiresAt)
                    .SetProperty(message => message.AttemptCount, message => message.AttemptCount + 1)
                    .SetProperty(message => message.LastError, (string?)null), ct);

            if (updated == 1)
            {
                leases.Add(new OutboxLease(
                    new OutboxEvent(
                        candidate.Id,
                        candidate.EventType,
                        candidate.Payload,
                        candidate.OccurredAtUtc),
                    token,
                    candidate.AttemptCount + 1,
                    expiresAt));
                if (leases.Count == batchSize)
                {
                    break;
                }
            }
        }

        return leases;
    }

    public async Task<bool> RenewLeaseAsync(
        OutboxLease lease,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken ct)
    {
        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration));
        }

        var updated = await OwnedLeaseQuery(lease, now)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(message => message.LeaseExpiresAtUtc, now.Add(leaseDuration)), ct);
        return updated == 1;
    }

    public async Task<bool> MarkPublishedAsync(
        OutboxLease lease,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var updated = await OwnedLeaseQuery(lease, now)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(message => message.PublishedAtUtc, now)
                .SetProperty(message => message.LeaseToken, (Guid?)null)
                .SetProperty(message => message.LeaseExpiresAtUtc, (DateTimeOffset?)null)
                .SetProperty(message => message.LastError, (string?)null), ct);
        return updated == 1;
    }

    public async Task<bool> ScheduleRetryAsync(
        OutboxLease lease,
        DateTimeOffset now,
        string safeError,
        TimeSpan retryDelay,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(safeError);
        if (retryDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retryDelay));
        }

        var error = safeError[..Math.Min(safeError.Length, 1000)];
        var updated = await OwnedLeaseQuery(lease, now)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(message => message.AvailableAtUtc, now.Add(retryDelay))
                .SetProperty(message => message.LastError, error)
                .SetProperty(message => message.LeaseToken, (Guid?)null)
                .SetProperty(message => message.LeaseExpiresAtUtc, (DateTimeOffset?)null), ct);
        return updated == 1;
    }

    private IQueryable<OutboxMessage> OwnedLeaseQuery(OutboxLease lease, DateTimeOffset now)
    {
        return dbContext.OutboxMessages.Where(message =>
            message.Id == lease.Event.Id
            && message.PublishedAtUtc == null
            && message.LeaseToken == lease.LeaseToken
            && message.LeaseExpiresAtUtc > now);
    }
}
