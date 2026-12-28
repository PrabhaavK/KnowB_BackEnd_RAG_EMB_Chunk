using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Application.Jobs;
using KnowledgeBase.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Infrastructure.Jobs;

public sealed class JobWorkerService(
    IServiceScopeFactory scopeFactory,
    JobLeaseManager leaseManager,
    IClock clock,
    IOptions<JobWorkerOptions> options,
    ILogger<JobWorkerService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            JobLease? lease;
            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IJobStore>();
                lease = await store.ClaimNextAsync(
                    clock.UtcNow,
                    TimeSpan.FromSeconds(options.Value.LeaseSeconds),
                    options.Value.MaxAttempts,
                    stoppingToken);
            }

            if (lease is null)
            {
                await Task.Delay(TimeSpan.FromSeconds(options.Value.PollSeconds), stoppingToken);
                continue;
            }

            await ExecuteLeaseAsync(lease, stoppingToken);
        }
    }

    private async Task ExecuteLeaseAsync(JobLease lease, CancellationToken stoppingToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<IJobStore>();
        var publisher = services.GetRequiredService<IJobProgressPublisher>();
        using var executionCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        using var renewalCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var renewal = leaseManager.KeepLeaseAsync(
            lease,
            executionCancellation,
            renewalCancellation.Token);

        try
        {
            var handler = services.GetServices<IBackgroundJobHandler>()
                .SingleOrDefault(candidate => candidate.JobType == lease.JobType);
            if (handler is null)
            {
                await store.FailAsync(
                    lease,
                    clock.UtcNow,
                    "NoHandlerRegistered",
                    isTransient: false,
                    options.Value.MaxAttempts,
                    TimeSpan.Zero,
                    stoppingToken);
                return;
            }

            var reporter = new JobProgressReporter(store, publisher, clock, lease);
            await handler.ExecuteAsync(lease, reporter, executionCancellation.Token);
            if (executionCancellation.IsCancellationRequested)
            {
                return;
            }

            var completedAt = clock.UtcNow;
            if (await store.CompleteAsync(lease, completedAt, stoppingToken))
            {
                await publisher.PublishAsync(
                    new JobProgressUpdate(
                        lease.JobId,
                        lease.ProjectId,
                        BackgroundJobStatus.Completed,
                        100,
                        completedAt),
                    stoppingToken);
            }
            else
            {
                logger.LogWarning(
                    "Completion was rejected for stale job lease {JobId}.",
                    lease.JobId);
            }
        }
        catch (OperationCanceledException) when (executionCancellation.IsCancellationRequested)
        {
        }
        catch (JobLeaseLostException)
        {
            logger.LogWarning(
                "Progress update was rejected for stale job lease {JobId}.",
                lease.JobId);
        }
        catch (Exception exception)
        {
            var safeErrorCode = exception is PermanentJobException permanent
                ? permanent.SafeErrorCode
                : exception.GetType().Name;
            var isTransient = exception is not PermanentJobException;
            var retryDelay = options.Value.GetRetryDelay(lease.AttemptCount);
            var failedAt = clock.UtcNow;
            var accepted = await store.FailAsync(
                lease,
                failedAt,
                safeErrorCode,
                isTransient,
                options.Value.MaxAttempts,
                retryDelay,
                stoppingToken);

            logger.LogError(
                "Job {JobId} failed with {ErrorCode}; the failure update was {UpdateAccepted}.",
                lease.JobId,
                safeErrorCode,
                accepted);

            var job = await store.GetAsync(lease.JobId, stoppingToken);
            if (accepted && job is not null)
            {
                await publisher.PublishAsync(
                    new JobProgressUpdate(
                        lease.JobId,
                        lease.ProjectId,
                        job.Status,
                        job.ProgressPercent,
                        failedAt),
                    stoppingToken);
            }
        }
        finally
        {
            renewalCancellation.Cancel();
            await renewal;
        }
    }
}
