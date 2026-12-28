namespace KnowledgeBase.Application.Jobs;

public sealed record OutboxEvent(
    Guid Id,
    string EventType,
    string Payload,
    DateTimeOffset OccurredAtUtc);
