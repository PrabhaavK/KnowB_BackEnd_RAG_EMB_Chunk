using KnowledgeBase.Application.Abstractions.Agents;
using KnowledgeBase.Application.Abstractions.AI;
using KnowledgeBase.Application.Abstractions.Documents;
using KnowledgeBase.Application.Abstractions.Indexing;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Infrastructure.Agents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Infrastructure.Worker;

/// <summary>Persists progress through the lease (fencing) and pushes it to subscribers.</summary>
public sealed class JobProgressReporter(IJobStore store, IRealtimeNotifier notifier, ClaimedJob job, int leaseSeconds) : IJobProgressReporter
{
    public int Percent { get; private set; }
    public string Stage { get; private set; } = "Queued";

    public async Task ReportAsync(int percent, string stage, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Percent = Math.Clamp(Math.Max(Percent, percent), 0, 100);
        Stage = stage.Length > 80 ? stage[..80] : stage;
        var lease = await store.RenewAsync(job.Id, job.LeaseToken, leaseSeconds, (byte)Percent, Stage, ct) ?? throw new LeaseLostException(job.Id);
        if (lease.CancelRequested) throw new OperationCanceledException("Job cancellation requested.");
        await notifier.JobUpdatedAsync(new JobUpdate(job.Id, job.ProjectId, job.Kind.ToString(), "Running", Percent, Stage, null,
            job.DocumentVersionId, job.WorkflowRunId), CancellationToken.None);
    }
}

/// <summary>
/// Claims jobs from SQL (lease + fencing token), runs each in its own DI scope, renews the lease in the
/// background, distinguishes invalid input (no retry) from transient failures (exponential backoff), and
/// recovers expired leases after crashes or restarts.
/// </summary>
public sealed class JobProcessorService(IServiceScopeFactory scopes, IJobStore store, IRealtimeNotifier notifier,
    IOptions<JobOptions> options, ILogger<JobProcessorService> logger) : BackgroundService
{
    private readonly JobOptions _o = options.Value;
    private readonly string _workerId = $"{Environment.MachineName}:{Environment.ProcessId}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); // let startup initialization finish
        var workers = Enumerable.Range(0, Math.Max(1, _o.WorkerCount)).Select(i => LoopAsync(i, stoppingToken)).ToList();
        await Task.WhenAll(workers);
    }

    private async Task LoopAsync(int index, CancellationToken stoppingToken)
    {
        var lastRecovery = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (index == 0 && DateTime.UtcNow - lastRecovery > TimeSpan.FromSeconds(30))
                {
                    var recovered = await store.RecoverExpiredAsync(stoppingToken);
                    if (recovered > 0) logger.LogWarning("Recovered {Count} job(s) with expired leases", recovered);
                    lastRecovery = DateTime.UtcNow;
                }

                var job = await store.ClaimNextAsync($"{_workerId}:{index}", _o.LeaseSeconds, stoppingToken);
                if (job is null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, _o.PollSeconds)), stoppingToken);
                    continue;
                }
                await ProcessAsync(job, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Job loop error; backing off");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ContinueWith(_ => { });
            }
        }
    }

    private async Task ProcessAsync(ClaimedJob job, CancellationToken stoppingToken)
    {
        logger.LogInformation("Job {JobId} ({Kind}) claimed, attempt {Attempt}/{Max}", job.Id, job.Kind, job.AttemptCount, job.MaxAttempts);
        using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var reporter = new JobProgressReporter(store, notifier, job, _o.LeaseSeconds);
        var cancelRequested = false;
        var leaseLost = false;

        // Background lease renewal keeps long model calls from losing the lease.
        var renewal = Task.Run(async () =>
        {
            var interval = TimeSpan.FromSeconds(Math.Max(5, _o.LeaseSeconds / 3));
            while (!jobCts.IsCancellationRequested)
            {
                try { await Task.Delay(interval, jobCts.Token); } catch (OperationCanceledException) { return; }
                var lease = await store.RenewAsync(job.Id, job.LeaseToken, _o.LeaseSeconds, (byte)reporter.Percent, reporter.Stage, CancellationToken.None);
                if (lease is null) { leaseLost = true; jobCts.Cancel(); return; }
                if (lease.CancelRequested) { cancelRequested = true; jobCts.Cancel(); return; }
            }
        });

        string finalStatus;
        string? errorCode = null;
        try
        {
            await using (var scope = scopes.CreateAsyncScope())
            {
                var sp = scope.ServiceProvider;
                var correlation = sp.GetRequiredService<ICorrelationContext>();
                correlation.CorrelationId = Guid.NewGuid();
                switch (job.Kind)
                {
                    case JobKind.Ingest:
                    case JobKind.Reindex:
                        await sp.GetRequiredService<IIngestionPipeline>().RunAsync(job, reporter, jobCts.Token);
                        break;
                    case JobKind.Cleanup:
                        await sp.GetRequiredService<IIngestionPipeline>().CleanupAsync(job, jobCts.Token);
                        break;
                    case JobKind.RunWorkflow:
                        await sp.GetRequiredService<IWorkflowExecutor>().ExecuteAsync(job, reporter, jobCts.Token);
                        break;
                }
            }
            finalStatus = await store.CompleteAsync(job.Id, job.LeaseToken, CancellationToken.None) ? "Succeeded" : "LeaseLost";
        }
        catch (Exception ex) when (ex is LeaseLostException || leaseLost)
        {
            logger.LogWarning("Job {JobId} lost its lease; another worker will retry it", job.Id);
            finalStatus = "LeaseLost";
        }
        catch (OperationCanceledException) when (cancelRequested || (!stoppingToken.IsCancellationRequested && !leaseLost))
        {
            await store.MarkCancelledAsync(job.Id, job.LeaseToken, CancellationToken.None);
            await CancelWorkflowRunAsync(job);
            finalStatus = "Cancelled";
        }
        catch (OperationCanceledException)
        {
            // Host shutdown: requeue immediately for the next start.
            await store.FailAsync(job.Id, job.LeaseToken, "shutdown", DateTime.UtcNow, CancellationToken.None);
            finalStatus = "RetryScheduled";
            errorCode = "shutdown";
        }
        catch (Exception ex)
        {
            var (code, retryable) = Classify(ex);
            errorCode = code;
            var retryAt = retryable && job.AttemptCount < job.MaxAttempts
                ? DateTime.UtcNow + RetryPolicy.Backoff(job.AttemptCount, _o.RetryBaseDelaySeconds, _o.RetryMaxDelaySeconds)
                : (DateTime?)null;
            await store.FailAsync(job.Id, job.LeaseToken, code, retryAt, CancellationToken.None);
            finalStatus = retryAt is null ? "Failed" : "RetryScheduled";
            logger.Log(retryAt is null ? LogLevel.Error : LogLevel.Warning, ex, "Job {JobId} failed with {Code}; status {Status}", job.Id, code, finalStatus);
        }
        finally
        {
            jobCts.Cancel();
            try { await renewal; } catch { /* renewal loop ends with the job */ }
        }

        if (finalStatus != "LeaseLost")
            await notifier.JobUpdatedAsync(new JobUpdate(job.Id, job.ProjectId, job.Kind.ToString(), finalStatus,
                finalStatus == "Succeeded" ? 100 : reporter.Percent, finalStatus == "Succeeded" ? "Completed" : reporter.Stage, errorCode,
                job.DocumentVersionId, job.WorkflowRunId), CancellationToken.None);
    }

    private async Task CancelWorkflowRunAsync(ClaimedJob job)
    {
        if (job.WorkflowRunId is not { } runId) return;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            var run = await db.WorkflowRuns.FirstOrDefaultAsync(r => r.Id == runId);
            if (run is null) return;
            run.Cancel(DateTime.UtcNow);
            await db.SaveChangesAsync();
        }
        catch (Exception ex) { logger.LogWarning(ex, "Could not cancel workflow run {RunId}", runId); }
    }

    internal static (string Code, bool Retryable) Classify(Exception ex) => ex switch
    {
        UnsupportedDocumentException u => (u.Code, false),
        AiProviderException a => (a.Code, a.IsTransient),
        AgentOutputException o => (o.Code, true),
        AgentBudgetExceededException => ("budget_exceeded", false),
        DbUpdateConcurrencyException => ("concurrency_conflict", true),
        Domain.Exceptions.DomainRuleException => ("invalid_state", false),
        TimeoutException => ("timeout", true),
        _ => ("unexpected_error", true)
    };
}
