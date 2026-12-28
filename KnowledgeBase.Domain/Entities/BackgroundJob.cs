using KnowledgeBase.Domain.Enums;

namespace KnowledgeBase.Domain.Entities;

public sealed class BackgroundJob
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public int CreatedByUserId { get; set; }
    public string JobType { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public BackgroundJobStatus Status { get; set; } = BackgroundJobStatus.Queued;
    public int ProgressPercent { get; set; }
    public int AttemptCount { get; set; }
    public DateTimeOffset AvailableAtUtc { get; set; }
    public Guid? LeaseToken { get; set; }
    public DateTimeOffset? LeaseExpiresAtUtc { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }

    public bool CanBeClaimed(DateTimeOffset now, int maxAttempts)
    {
        return AttemptCount < maxAttempts
            && (((Status is BackgroundJobStatus.Queued or BackgroundJobStatus.RetryScheduled)
                    && AvailableAtUtc <= now)
                || (Status == BackgroundJobStatus.Running
                    && LeaseExpiresAtUtc <= now));
    }

    public bool Claim(Guid leaseToken, DateTimeOffset now, TimeSpan leaseDuration, int maxAttempts)
    {
        if (leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);
        if (leaseToken == Guid.Empty)
        {
            throw new ArgumentException("A lease token is required.", nameof(leaseToken));
        }

        if (!CanBeClaimed(now, maxAttempts))
        {
            return false;
        }

        Status = BackgroundJobStatus.Running;
        AttemptCount++;
        LeaseToken = leaseToken;
        LeaseExpiresAtUtc = now.Add(leaseDuration);
        LastError = null;
        UpdatedAtUtc = now;
        return true;
    }

    public bool RenewLease(Guid leaseToken, DateTimeOffset now, TimeSpan leaseDuration)
    {
        if (!OwnsLease(leaseToken, now))
        {
            return false;
        }

        LeaseExpiresAtUtc = now.Add(leaseDuration);
        UpdatedAtUtc = now;
        return true;
    }

    public bool Complete(Guid leaseToken, DateTimeOffset now)
    {
        if (!OwnsLease(leaseToken, now))
        {
            return false;
        }

        Status = BackgroundJobStatus.Completed;
        ProgressPercent = 100;
        CompletedAtUtc = now;
        UpdatedAtUtc = now;
        ClearLease();
        return true;
    }

    public bool Fail(
        Guid leaseToken,
        DateTimeOffset now,
        string safeError,
        bool isTransient,
        int maxAttempts,
        TimeSpan retryDelay)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(safeError);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);
        if (retryDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retryDelay));
        }
        if (!OwnsLease(leaseToken, now))
        {
            return false;
        }

        LastError = safeError[..Math.Min(safeError.Length, 1000)];
        Status = isTransient && AttemptCount < maxAttempts
            ? BackgroundJobStatus.RetryScheduled
            : BackgroundJobStatus.Failed;
        AvailableAtUtc = Status == BackgroundJobStatus.RetryScheduled
            ? now.Add(retryDelay)
            : AvailableAtUtc;
        UpdatedAtUtc = now;
        ClearLease();
        return true;
    }

    public bool ReportProgress(Guid leaseToken, DateTimeOffset now, int progressPercent)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(progressPercent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(progressPercent, 100);
        if (!OwnsLease(leaseToken, now))
        {
            return false;
        }

        ProgressPercent = Math.Max(ProgressPercent, progressPercent);
        UpdatedAtUtc = now;
        return true;
    }

    private bool OwnsLease(Guid leaseToken, DateTimeOffset now)
    {
        return Status == BackgroundJobStatus.Running
            && LeaseToken == leaseToken
            && LeaseExpiresAtUtc > now;
    }

    private void ClearLease()
    {
        LeaseToken = null;
        LeaseExpiresAtUtc = null;
    }
}
