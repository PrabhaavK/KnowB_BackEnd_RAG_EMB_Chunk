namespace KnowledgeBase.Application.Jobs;

public sealed record OutboxLease(
    OutboxEvent Event,
    Guid LeaseToken,
    int AttemptCount,
    DateTimeOffset LeaseExpiresAtUtc);
