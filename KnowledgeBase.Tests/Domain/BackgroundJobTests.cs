using KnowledgeBase.Domain.Entities;
using KnowledgeBase.Domain.Enums;

namespace KnowledgeBase.Tests.Domain;

public sealed class BackgroundJobTests
{
    [Fact]
    public void Claim_WhenLeaseExpires_ReclaimsWithNewFencingToken()
    {
        var now = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        var oldToken = Guid.NewGuid();
        var newToken = Guid.NewGuid();
        var job = NewJob(now);

        Assert.True(job.Claim(oldToken, now, TimeSpan.FromMinutes(1), maxAttempts: 3));
        Assert.False(job.Claim(newToken, now.AddSeconds(59), TimeSpan.FromMinutes(1), maxAttempts: 3));
        Assert.True(job.Claim(newToken, now.AddMinutes(1), TimeSpan.FromMinutes(1), maxAttempts: 3));

        Assert.Equal(2, job.AttemptCount);
        Assert.Equal(BackgroundJobStatus.Running, job.Status);
        Assert.Equal(newToken, job.LeaseToken);
    }

    [Fact]
    public void Complete_WhenLeaseWasReclaimed_RejectsStaleWorker()
    {
        var now = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        var oldToken = Guid.NewGuid();
        var newToken = Guid.NewGuid();
        var job = NewJob(now);
        job.Claim(oldToken, now, TimeSpan.FromMinutes(1), maxAttempts: 3);
        job.Claim(newToken, now.AddMinutes(1), TimeSpan.FromMinutes(1), maxAttempts: 3);

        var completed = job.Complete(oldToken, now.AddMinutes(1).AddSeconds(1));

        Assert.False(completed);
        Assert.Equal(BackgroundJobStatus.Running, job.Status);
        Assert.Equal(newToken, job.LeaseToken);
    }

    [Fact]
    public void Fail_WhenTransientAndAttemptsRemain_SchedulesRetryAfterBackoff()
    {
        var now = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        var token = Guid.NewGuid();
        var job = NewJob(now);
        job.Claim(token, now, TimeSpan.FromMinutes(1), maxAttempts: 3);

        var failed = job.Fail(
            token,
            now.AddSeconds(1),
            "TemporaryFailure",
            isTransient: true,
            maxAttempts: 3,
            TimeSpan.FromSeconds(10));

        Assert.True(failed);
        Assert.Equal(BackgroundJobStatus.RetryScheduled, job.Status);
        Assert.Equal(now.AddSeconds(11), job.AvailableAtUtc);
        Assert.Null(job.LeaseToken);
    }

    [Fact]
    public void ReportProgress_WhenLeaseIsExpired_RejectsStaleWorker()
    {
        var now = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        var token = Guid.NewGuid();
        var job = NewJob(now);
        job.Claim(token, now, TimeSpan.FromSeconds(1), maxAttempts: 3);

        var reported = job.ReportProgress(token, now.AddSeconds(1), 50);

        Assert.False(reported);
        Assert.Equal(0, job.ProgressPercent);
    }

    private static BackgroundJob NewJob(DateTimeOffset availableAt)
    {
        return new BackgroundJob
        {
            Id = Guid.NewGuid(),
            ProjectId = Guid.NewGuid(),
            CreatedByUserId = 1,
            JobType = "test",
            Payload = "{}",
            CreatedAtUtc = availableAt,
            AvailableAtUtc = availableAt
        };
    }
}
