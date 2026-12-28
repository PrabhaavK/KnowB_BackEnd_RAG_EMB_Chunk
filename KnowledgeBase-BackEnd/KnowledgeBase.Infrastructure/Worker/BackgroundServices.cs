using System.Text.Json;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Services;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Infrastructure.Operations;
using KnowledgeBase.Persistence.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Infrastructure.Worker;

/// <summary>Delivers ops.OutboxEvents with leases and retries. Consumers are idempotent (event Id = dedup key).</summary>
public sealed class OutboxDispatcherService(SqlOutboxStore outbox, IServiceScopeFactory scopes, IRealtimeNotifier notifier,
    IOptions<OutboxOptions> options, ILogger<OutboxDispatcherService> logger) : BackgroundService
{
    private readonly OutboxOptions _o = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(4), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var batch = await outbox.ClaimBatchAsync(_o.BatchSize, _o.LeaseSeconds, stoppingToken);
                foreach (var message in batch)
                {
                    try
                    {
                        await HandleAsync(message, stoppingToken);
                        await outbox.MarkPublishedAsync(message.Id, message.LeaseToken, stoppingToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        var retry = DateTime.UtcNow + RetryPolicy.Backoff(message.Attempts + 1, _o.RetryBaseDelaySeconds, _o.RetryMaxDelaySeconds);
                        logger.LogWarning(ex, "Outbox event {Id} ({Type}) failed; retry at {RetryAt}", message.Id, message.EventType, retry);
                        await outbox.MarkFailedAsync(message.Id, message.LeaseToken, retry, stoppingToken);
                    }
                }
                if (batch.Count == 0) await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, _o.PollSeconds)), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Outbox loop error");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ContinueWith(_ => { });
            }
        }
    }

    private async Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(message.PayloadJson);
        if (message.EventType == "DocumentRevoked" && doc.RootElement.TryGetProperty("versionIds", out var ids))
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            var scheduler = scope.ServiceProvider.GetRequiredService<JobScheduler>();
            foreach (var idEl in ids.EnumerateArray())
            {
                var versionId = idEl.GetInt64();
                var owner = await db.DocumentVersions.Where(v => v.Id == versionId).Select(v => (Guid?)v.UploadedByUserId).FirstOrDefaultAsync(ct);
                if (owner is null) continue;
                await scheduler.EnqueueDocumentJobAsync(message.ProjectId, owner.Value, JobKind.Cleanup, versionId, DateTime.UtcNow, ct);
            }
            await db.SaveChangesAsync(ct);
        }

        var payload = JsonSerializer.Deserialize<JsonElement>(message.PayloadJson);
        await notifier.ProjectEventAsync(message.ProjectId, ToCamel(message.EventType), payload, ct);
    }

    private static string ToCamel(string s) => string.IsNullOrEmpty(s) ? s : char.ToLowerInvariant(s[0]) + s[1..];
}

/// <summary>Periodic reconciliation: orphan files, stale vectors of revoked documents, completed-job retention.</summary>
public sealed class MaintenanceService(IServiceScopeFactory scopes, IFileStoreMaintenance files, ILogger<MaintenanceService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken).ContinueWith(_ => { });
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Maintenance pass failed"); }
            try { await Task.Delay(TimeSpan.FromMinutes(30), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();

        // 1. Orphan originals (staged but never committed) older than a day.
        var known = (await db.DocumentVersions.AsNoTracking().Select(v => v.StorageKey).ToListAsync(ct)).ToHashSet();
        var removed = 0;
        foreach (var key in files.KeysOlderThan(DateTime.UtcNow.AddDays(-1)).Where(k => !known.Contains(k)).Take(500))
        {
            await files.DeleteKeyAsync(key, ct);
            removed++;
        }
        if (removed > 0) logger.LogInformation("Removed {Count} orphan file(s)", removed);

        // 2. Vectors still indexed for revoked documents (e.g. cleanup job exhausted retries).
        var stale = await db.ChunkEmbeddings.Where(e => e.Status == EmbeddingStatus.Indexed
                && db.DocumentChunks.Any(c => c.Id == e.ChunkId && c.DocumentVersion!.Document!.IsRevoked))
            .Take(2000).ToListAsync(ct);
        foreach (var e in stale) e.MarkDeleted();

        // 3. Retention: completed jobs older than 90 days.
        var cutoff = DateTime.UtcNow.AddDays(-90);
        var old = await db.Jobs.Where(j => j.Status == JobStatus.Succeeded && j.CompletedUtc < cutoff).Take(1000).ToListAsync(ct);
        db.Jobs.RemoveRange(old);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Maintenance view over the local file store.</summary>
public interface IFileStoreMaintenance
{
    IEnumerable<string> KeysOlderThan(DateTime utc);
    Task DeleteKeyAsync(string key, CancellationToken ct);
}

public sealed class LocalFileStoreMaintenance(LocalFileStore store) : IFileStoreMaintenance
{
    public IEnumerable<string> KeysOlderThan(DateTime utc) => store.EnumerateKeysOlderThan(utc);
    public Task DeleteKeyAsync(string key, CancellationToken ct) => store.DeleteAsync(key, ct);
}
