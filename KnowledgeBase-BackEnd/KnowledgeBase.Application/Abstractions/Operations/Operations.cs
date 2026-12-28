using KnowledgeBase.Domain.Enums;

namespace KnowledgeBase.Application.Abstractions.Operations;

public interface IClock
{
    DateTime UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTime UtcNow
    {
        get
        {
            // datetime2(3) precision: truncate to milliseconds for stable round-trips.
            var now = DateTime.UtcNow;
            return new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
        }
    }
}

/// <summary>Correlates HTTP requests, jobs and agent executions.</summary>
public interface ICorrelationContext
{
    Guid CorrelationId { get; set; }
}

public sealed class CorrelationContext : ICorrelationContext
{
    public Guid CorrelationId { get; set; } = Guid.NewGuid();
}

/// <summary>Append-only audit. Never record secrets, tokens or raw prompts.</summary>
public interface IAuditWriter
{
    Task WriteAsync(AuditEntry entry, CancellationToken ct = default);
}

public sealed record AuditEntry(string Action, string EntityType, string EntityKey, AuditOutcome Outcome,
    long? ProjectId = null, Guid? ActorUserId = null, object? Detail = null);

/// <summary>Real-time push to authorized clients (SignalR adapter in the API). Polling remains the fallback.</summary>
public interface IRealtimeNotifier
{
    Task JobUpdatedAsync(JobUpdate update, CancellationToken ct = default);
    Task ProjectEventAsync(long projectId, string eventType, object payload, CancellationToken ct = default);
}

public sealed record JobUpdate(long JobId, long ProjectId, string Kind, string Status, int ProgressPercent, string? Stage,
    string? ErrorCode, long? DocumentVersionId, long? WorkflowRunId);

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct = default);
}
