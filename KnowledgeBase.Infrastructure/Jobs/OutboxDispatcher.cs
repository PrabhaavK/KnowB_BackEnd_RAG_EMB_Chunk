using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Application.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Infrastructure.Jobs;

public sealed class OutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    IClock clock,
    IOptions<OutboxOptions> options,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    private readonly OutboxOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            IReadOnlyList<OutboxLease> leases;
            try
            {
                using var scope = scopeFactory.CreateScope();
                var store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();
                leases = await store.ClaimBatchAsync(
                    clock.UtcNow,
                    TimeSpan.FromSeconds(_options.LeaseSeconds),
                    _options.BatchSize,
                    stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(
                    "Outbox polling failed ({ExceptionType}); polling will retry.",
                    exception.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(_options.PollSeconds), stoppingToken);
                continue;
            }

            if (leases.Count > 0)
            {
                await Task.WhenAll(leases.Select(lease => DispatchSafelyAsync(lease, stoppingToken)));
            }
            else
            {
                await Task.Delay(TimeSpan.FromSeconds(_options.PollSeconds), stoppingToken);
            }
        }
    }

    private async Task DispatchSafelyAsync(OutboxLease lease, CancellationToken stoppingToken)
    {
        try
        {
            await DispatchAsync(lease, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogError(
                "Outbox dispatch failed for {MessageId} ({ExceptionType}); the lease will be reclaimed.",
                lease.Event.Id,
                exception.GetType().Name);
        }
    }

    private async Task DispatchAsync(OutboxLease lease, CancellationToken stoppingToken)
    {
        using var scope = scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();
        var consumers = scope.ServiceProvider
            .GetServices<IIdempotentOutboxConsumer>()
            .Where(consumer => consumer.CanHandle(lease.Event.EventType))
            .ToArray();

        if (consumers.Length == 0)
        {
            await ScheduleRetryAsync(
                store,
                lease,
                "No consumer is registered for this event type.",
                stoppingToken);
            return;
        }

        if (consumers.Select(consumer => consumer.ConsumerName)
            .Distinct(StringComparer.Ordinal)
            .Count() != consumers.Length)
        {
            await ScheduleRetryAsync(
                store,
                lease,
                "Outbox consumer names are not unique for this event type.",
                stoppingToken);
            return;
        }

        using var handlerCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        using var renewalCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var renewalTask = RenewLeaseAsync(lease, handlerCts, renewalCts.Token);
        Exception? failure = null;
        var leaseLost = false;

        try
        {
            foreach (var consumer in consumers)
            {
                handlerCts.Token.ThrowIfCancellationRequested();
                await consumer.HandleIdempotentlyAsync(lease.Event, handlerCts.Token);
            }
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            leaseLost = true;
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            renewalCts.Cancel();
            await renewalTask;
        }

        if (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        if (leaseLost)
        {
            logger.LogWarning(
                "Outbox lease {MessageId} was lost; its event remains eligible for reclaim.",
                lease.Event.Id);
            return;
        }
        if (failure is not null)
        {
            await ScheduleRetryAsync(
                store,
                lease,
                failure.GetType().Name,
                stoppingToken);
            return;
        }

        if (!await store.MarkPublishedAsync(lease, clock.UtcNow, stoppingToken))
        {
            logger.LogWarning(
                "Outbox lease {MessageId} could not be acknowledged because it is no longer owned.",
                lease.Event.Id);
        }
    }

    private async Task RenewLeaseAsync(
        OutboxLease lease,
        CancellationTokenSource handlerCts,
        CancellationToken renewalToken)
    {
        var renewalInterval = TimeSpan.FromSeconds(Math.Max(1, _options.LeaseSeconds / 3));
        try
        {
            while (!renewalToken.IsCancellationRequested)
            {
                await Task.Delay(renewalInterval, renewalToken);
                using var scope = scopeFactory.CreateScope();
                var store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();
                if (!await store.RenewLeaseAsync(
                    lease,
                    clock.UtcNow,
                    TimeSpan.FromSeconds(_options.LeaseSeconds),
                    renewalToken))
                {
                    handlerCts.Cancel();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (renewalToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogError(
                "Outbox lease renewal failed for {MessageId} ({ExceptionType}).",
                lease.Event.Id,
                exception.GetType().Name);
            handlerCts.Cancel();
        }
    }

    private async Task ScheduleRetryAsync(
        IOutboxStore store,
        OutboxLease lease,
        string safeError,
        CancellationToken ct)
    {
        var scheduled = await store.ScheduleRetryAsync(
            lease,
            clock.UtcNow,
            safeError,
            _options.GetRetryDelay(lease.AttemptCount),
            ct);
        if (!scheduled)
        {
            logger.LogWarning(
                "Outbox lease {MessageId} could not schedule a retry because it is no longer owned.",
                lease.Event.Id);
        }
    }
}
