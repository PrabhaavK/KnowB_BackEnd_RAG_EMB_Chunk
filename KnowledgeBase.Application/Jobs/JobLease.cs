namespace KnowledgeBase.Application.Jobs;

public sealed record JobLease(
    Guid JobId,
    Guid ProjectId,
    string JobType,
    string Payload,
    Guid LeaseToken,
    int AttemptCount,
    DateTimeOffset LeaseExpiresAtUtc);
