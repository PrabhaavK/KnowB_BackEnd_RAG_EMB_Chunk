using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Application.Jobs;
using KnowledgeBase.Domain.Entities;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Persistence.Jobs;

public sealed class SqlJobStore(ApplicationDbContext dbContext) : IJobStore
{
    public async Task EnqueueAsync(BackgroundJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        await dbContext.BackgroundJobs.AddAsync(job, ct);
        await dbContext.SaveChangesAsync(ct);
    }

    public async Task<JobLease?> ClaimNextAsync(
        DateTimeOffset now,
        TimeSpan leaseDuration,
        int maxAttempts,
        CancellationToken ct)
    {
        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration));
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);

        await dbContext.BackgroundJobs
            .Where(job => job.Status == BackgroundJobStatus.Running
                && job.LeaseExpiresAtUtc <= now
                && job.AttemptCount >= maxAttempts)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(job => job.Status, BackgroundJobStatus.Failed)
                .SetProperty(job => job.LastError, "Lease expired after maximum attempts.")
                .SetProperty(job => job.LeaseToken, (Guid?)null)
                .SetProperty(job => job.LeaseExpiresAtUtc, (DateTimeOffset?)null)
                .SetProperty(job => job.UpdatedAtUtc, now), ct);

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var candidate = await dbContext.BackgroundJobs
                .AsNoTracking()
                .Where(job => job.AttemptCount < maxAttempts
                    && ((job.Status == BackgroundJobStatus.Queued
                            || job.Status == BackgroundJobStatus.RetryScheduled)
                        && job.AvailableAtUtc <= now
                        || job.Status == BackgroundJobStatus.Running
                            && job.LeaseExpiresAtUtc <= now))
                .OrderBy(job => job.AvailableAtUtc)
                .ThenBy(job => job.CreatedAtUtc)
                .Select(job => new
                {
                    job.Id,
                    job.ProjectId,
                    job.JobType,
                    job.Payload,
                    job.AttemptCount,
                    job.Status,
                    job.AvailableAtUtc,
                    job.LeaseExpiresAtUtc
                })
                .FirstOrDefaultAsync(ct);

            if (candidate is null)
            {
                return null;
            }

            var leaseToken = Guid.NewGuid();
            var leaseExpiresAtUtc = now.Add(leaseDuration);
            var updated = await dbContext.BackgroundJobs
                .Where(job => job.Id == candidate.Id
                    && job.AttemptCount < maxAttempts
                    && ((job.Status == BackgroundJobStatus.Queued
                            || job.Status == BackgroundJobStatus.RetryScheduled)
                        && job.AvailableAtUtc <= now
                        || job.Status == BackgroundJobStatus.Running
                            && job.LeaseExpiresAtUtc <= now))
                .ExecuteUpdateAsync(updates => updates
                    .SetProperty(job => job.Status, BackgroundJobStatus.Running)
                    .SetProperty(job => job.AttemptCount, job => job.AttemptCount + 1)
                    .SetProperty(job => job.LeaseToken, leaseToken)
                    .SetProperty(job => job.LeaseExpiresAtUtc, leaseExpiresAtUtc)
                    .SetProperty(job => job.LastError, (string?)null)
                    .SetProperty(job => job.UpdatedAtUtc, now), ct);

            if (updated == 1)
            {
                return new JobLease(
                    candidate.Id,
                    candidate.ProjectId,
                    candidate.JobType,
                    candidate.Payload,
                    leaseToken,
                    candidate.AttemptCount + 1,
                    leaseExpiresAtUtc);
            }
        }

        return null;
    }

    public async Task<bool> RenewLeaseAsync(
        JobLease lease,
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
            .SetProperty(job => job.LeaseExpiresAtUtc, now.Add(leaseDuration))
            .SetProperty(job => job.UpdatedAtUtc, now), ct);
        return updated == 1;
    }

    public async Task<bool> CompleteAsync(
        JobLease lease,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var updated = await OwnedLeaseQuery(lease, now)
            .ExecuteUpdateAsync(updates => updates
            .SetProperty(job => job.Status, BackgroundJobStatus.Completed)
            .SetProperty(job => job.ProgressPercent, 100)
            .SetProperty(job => job.CompletedAtUtc, now)
            .SetProperty(job => job.UpdatedAtUtc, now)
            .SetProperty(job => job.LeaseToken, (Guid?)null)
            .SetProperty(job => job.LeaseExpiresAtUtc, (DateTimeOffset?)null), ct);
        return updated == 1;
    }

    public async Task<bool> FailAsync(
        JobLease lease,
        DateTimeOffset now,
        string safeError,
        bool isTransient,
        int maxAttempts,
        TimeSpan retryDelay,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(safeError);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);
        if (retryDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retryDelay));
        }

        var retry = isTransient && lease.AttemptCount < maxAttempts;
        var status = retry
            ? BackgroundJobStatus.RetryScheduled
            : BackgroundJobStatus.Failed;
        var error = safeError[..Math.Min(safeError.Length, 1000)];
        var availableAt = retry ? now.Add(retryDelay) : now;

        var updated = await OwnedLeaseQuery(lease, now)
            .ExecuteUpdateAsync(updates => updates
            .SetProperty(job => job.Status, status)
            .SetProperty(job => job.LastError, error)
            .SetProperty(job => job.AvailableAtUtc, availableAt)
            .SetProperty(job => job.UpdatedAtUtc, now)
            .SetProperty(job => job.LeaseToken, (Guid?)null)
            .SetProperty(job => job.LeaseExpiresAtUtc, (DateTimeOffset?)null), ct);
        return updated == 1;
    }

    public async Task<bool> ReportProgressAsync(
        JobLease lease,
        DateTimeOffset now,
        int progressPercent,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(progressPercent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(progressPercent, 100);

        var updated = await OwnedLeaseQuery(lease, now)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(
                    job => job.ProgressPercent,
                    job => job.ProgressPercent < progressPercent
                        ? progressPercent
                        : job.ProgressPercent)
                .SetProperty(job => job.UpdatedAtUtc, now), ct);
        return updated == 1;
    }

    public async Task<bool> RetryAsync(Guid jobId, DateTimeOffset now, CancellationToken ct)
    {
        var updated = await dbContext.BackgroundJobs
            .Where(job => job.Id == jobId && job.Status == BackgroundJobStatus.Failed)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(job => job.Status, BackgroundJobStatus.Queued)
                .SetProperty(job => job.ProgressPercent, 0)
                .SetProperty(job => job.AttemptCount, 0)
                .SetProperty(job => job.AvailableAtUtc, now)
                .SetProperty(job => job.LastError, (string?)null)
                .SetProperty(job => job.LeaseToken, (Guid?)null)
                .SetProperty(job => job.LeaseExpiresAtUtc, (DateTimeOffset?)null)
                .SetProperty(job => job.CompletedAtUtc, (DateTimeOffset?)null)
                .SetProperty(job => job.UpdatedAtUtc, now), ct);
        return updated == 1;
    }

    public async Task<bool> CancelAsync(Guid jobId, DateTimeOffset now, CancellationToken ct)
    {
        var updated = await dbContext.BackgroundJobs
            .Where(job => job.Id == jobId
                && (job.Status == BackgroundJobStatus.Queued
                    || job.Status == BackgroundJobStatus.RetryScheduled
                    || job.Status == BackgroundJobStatus.Running))
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(job => job.Status, BackgroundJobStatus.Cancelled)
                .SetProperty(job => job.LeaseToken, (Guid?)null)
                .SetProperty(job => job.LeaseExpiresAtUtc, (DateTimeOffset?)null)
                .SetProperty(job => job.UpdatedAtUtc, now), ct);
        return updated == 1;
    }

    public async Task<IReadOnlyList<BackgroundJob>> ListAsync(
        BackgroundJobStatus? status,
        Guid? projectId,
        int skip,
        int take,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
        if (take > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(take), "A maximum of 100 jobs may be returned.");
        }

        var query = dbContext.BackgroundJobs.AsNoTracking();
        if (status.HasValue)
        {
            query = query.Where(job => job.Status == status.Value);
        }
        if (projectId.HasValue)
        {
            query = query.Where(job => job.ProjectId == projectId.Value);
        }

        return await query
            .OrderByDescending(job => job.CreatedAtUtc)
            .ThenBy(job => job.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);
    }

    public Task<BackgroundJob?> GetAsync(Guid jobId, CancellationToken ct)
    {
        return dbContext.BackgroundJobs
            .AsNoTracking()
            .SingleOrDefaultAsync(job => job.Id == jobId, ct);
    }

    public Task<Guid?> GetProjectIdAsync(Guid jobId, CancellationToken ct)
    {
        return dbContext.BackgroundJobs
            .Where(job => job.Id == jobId)
            .Select(job => (Guid?)job.ProjectId)
            .SingleOrDefaultAsync(ct);
    }

    private IQueryable<BackgroundJob> OwnedLeaseQuery(JobLease lease, DateTimeOffset now)
    {
        return dbContext.BackgroundJobs.Where(job =>
            job.Id == lease.JobId
            && job.Status == BackgroundJobStatus.Running
            && job.LeaseToken == lease.LeaseToken
            && job.LeaseExpiresAtUtc > now);
    }
}
