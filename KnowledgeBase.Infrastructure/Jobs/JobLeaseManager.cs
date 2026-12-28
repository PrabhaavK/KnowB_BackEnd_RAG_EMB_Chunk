using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Application.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Infrastructure.Jobs;

public sealed class JobLeaseManager(
    IServiceScopeFactory scopeFactory,
    IClock clock,
    IOptions<JobWorkerOptions> options,
    ILogger<JobLeaseManager> logger)
{
    public async Task KeepLeaseAsync(
        JobLease lease,
        CancellationTokenSource executionCancellation,
        CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, options.Value.LeaseSeconds / 3));
        using var timer = new PeriodicTimer(interval);

        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<IJobStore>();
                var renewed = await store.RenewLeaseAsync(
                    lease,
                    clock.UtcNow,
                    TimeSpan.FromSeconds(options.Value.LeaseSeconds),
                    ct);
                if (!renewed)
                {
                    executionCancellation.Cancel();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogError(
                "Could not renew lease for job {JobId}; cancelling its execution. Error type: {ErrorType}.",
                lease.JobId,
                exception.GetType().Name);
            executionCancellation.Cancel();
            throw;
        }
    }
}
