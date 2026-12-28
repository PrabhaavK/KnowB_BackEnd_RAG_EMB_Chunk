using System.Security.Claims;
using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Application.Jobs;
using KnowledgeBase.Domain.Constants;
using KnowledgeBase.Domain.Entities;
using KnowledgeBase.Domain.Enums;
using KnowBase.API.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace KnowledgeBase.Tests.Jobs;

public sealed class JobEndpointsTests
{
    [Fact]
    public async Task GetStatus_WhenCallerIsNotOwnerOrAdmin_ForbidsAccess()
    {
        var job = NewJob(17);
        var controller = CreateJobsController(new StubJobStore(job), User(29));

        var response = await controller.GetStatus(job.Id, CancellationToken.None);

        Assert.IsType<ForbidResult>(response.Result);
    }

    [Fact]
    public async Task GetStatus_WhenCallerOwnsJob_ReturnsStatusWithoutPayload()
    {
        var job = NewJob(17);
        var controller = CreateJobsController(new StubJobStore(job), User(17));

        var response = await controller.GetStatus(job.Id, CancellationToken.None);

        var result = Assert.IsType<OkObjectResult>(response.Result);
        var status = Assert.IsType<KnowBase.API.Contracts.Jobs.JobStatusResponse>(result.Value);
        Assert.Equal(job.Id, status.Id);
        Assert.Null(result.Value.GetType().GetProperty("Payload"));
    }

    [Fact]
    public async Task Retry_WhenJobIsNotFailed_ReturnsConflict()
    {
        var job = NewJob(17);
        var controller = CreateJobsController(new StubJobStore(job), User(17));

        var response = await controller.Retry(job.Id, CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(response.Result);
    }

    [Fact]
    public async Task Retry_WhenCallerOwnsFailedJob_QueuesItAgain()
    {
        var job = NewJob(17);
        job.Status = BackgroundJobStatus.Failed;
        job.AttemptCount = 3;
        var controller = CreateJobsController(new StubJobStore(job), User(17));

        var response = await controller.Retry(job.Id, CancellationToken.None);

        var result = Assert.IsType<OkObjectResult>(response.Result);
        var status = Assert.IsType<KnowBase.API.Contracts.Jobs.JobStatusResponse>(result.Value);
        Assert.Equal(BackgroundJobStatus.Queued, status.Status);
        Assert.Equal(0, status.AttemptCount);
    }

    [Fact]
    public async Task Cancel_WhenCallerOwnsQueuedJob_CancelsAndReturnsUpdatedStatus()
    {
        var job = NewJob(17);
        var controller = CreateJobsController(new StubJobStore(job), User(17));

        var response = await controller.Cancel(job.Id, CancellationToken.None);

        var result = Assert.IsType<OkObjectResult>(response.Result);
        var status = Assert.IsType<KnowBase.API.Contracts.Jobs.JobStatusResponse>(result.Value);
        Assert.Equal(BackgroundJobStatus.Cancelled, status.Status);
    }

    [Fact]
    public async Task Cancel_WhenCallerOwnsRunningJob_ClearsLeaseAndFencesWorker()
    {
        var job = NewJob(17);
        job.Status = BackgroundJobStatus.Running;
        job.LeaseToken = Guid.NewGuid();
        job.LeaseExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(1);
        var controller = CreateJobsController(new StubJobStore(job), User(17));

        var response = await controller.Cancel(job.Id, CancellationToken.None);

        var result = Assert.IsType<OkObjectResult>(response.Result);
        var status = Assert.IsType<KnowBase.API.Contracts.Jobs.JobStatusResponse>(result.Value);
        Assert.Equal(BackgroundJobStatus.Cancelled, status.Status);
        Assert.Null(job.LeaseToken);
        Assert.Null(job.LeaseExpiresAtUtc);
    }

    [Fact]
    public async Task AdminList_WhenStatusIsInvalid_ReturnsBadRequest()
    {
        var controller = new AdminJobsController(new StubJobStore(NewJob(17)));

        var response = await controller.List(
            "not-a-status",
            null,
            page: 1,
            pageSize: 50,
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(response.Result);
    }

    [Fact]
    public async Task AdminList_WhenPaginationExceedsLimits_ReturnsBadRequest()
    {
        var controller = new AdminJobsController(new StubJobStore(NewJob(17)));

        var response = await controller.List(
            null,
            null,
            page: 1,
            pageSize: 101,
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(response.Result);
    }

    private static JobsController CreateJobsController(IJobStore store, ClaimsPrincipal user)
    {
        var controller = new JobsController(store, new FixedClock(
            new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero)));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = user }
        };
        return controller;
    }

    private static ClaimsPrincipal User(int id, bool isAdmin = false)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, id.ToString())
        };
        if (isAdmin)
        {
            claims.Add(new Claim(ClaimTypes.Role, RoleNames.Admin));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    private static BackgroundJob NewJob(int ownerId)
    {
        return new BackgroundJob
        {
            Id = Guid.NewGuid(),
            ProjectId = Guid.NewGuid(),
            CreatedByUserId = ownerId,
            JobType = "test",
            Payload = "private payload",
            Status = BackgroundJobStatus.Queued,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            AvailableAtUtc = DateTimeOffset.UtcNow
        };
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }

    private sealed class StubJobStore(BackgroundJob job) : IJobStore
    {
        public Task EnqueueAsync(BackgroundJob value, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<JobLease?> ClaimNextAsync(
            DateTimeOffset now,
            TimeSpan leaseDuration,
            int maxAttempts,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> RenewLeaseAsync(
            JobLease lease,
            DateTimeOffset now,
            TimeSpan leaseDuration,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> CompleteAsync(
            JobLease lease,
            DateTimeOffset now,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> FailAsync(
            JobLease lease,
            DateTimeOffset now,
            string safeError,
            bool isTransient,
            int maxAttempts,
            TimeSpan retryDelay,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> ReportProgressAsync(
            JobLease lease,
            DateTimeOffset now,
            int progressPercent,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> RetryAsync(Guid jobId, DateTimeOffset now, CancellationToken ct)
        {
            if (jobId != job.Id || job.Status != BackgroundJobStatus.Failed)
            {
                return Task.FromResult(false);
            }

            job.Status = BackgroundJobStatus.Queued;
            job.AttemptCount = 0;
            return Task.FromResult(true);
        }

        public Task<bool> CancelAsync(Guid jobId, DateTimeOffset now, CancellationToken ct)
        {
            if (jobId != job.Id
                || job.Status is not (BackgroundJobStatus.Queued
                    or BackgroundJobStatus.RetryScheduled
                    or BackgroundJobStatus.Running))
            {
                return Task.FromResult(false);
            }

            job.Status = BackgroundJobStatus.Cancelled;
            job.LeaseToken = null;
            job.LeaseExpiresAtUtc = null;
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<BackgroundJob>> ListAsync(
            BackgroundJobStatus? status,
            Guid? projectId,
            int skip,
            int take,
            CancellationToken ct)
        {
            IReadOnlyList<BackgroundJob> jobs = job.Status == status || status is null
                ? [job]
                : [];
            return Task.FromResult(jobs);
        }

        public Task<BackgroundJob?> GetAsync(Guid jobId, CancellationToken ct) =>
            Task.FromResult(jobId == job.Id ? job : null);

        public Task<Guid?> GetProjectIdAsync(Guid jobId, CancellationToken ct) =>
            Task.FromResult<Guid?>(jobId == job.Id ? job.ProjectId : null);
    }
}
