using KnowledgeBase.Application.Jobs;

namespace KnowledgeBase.Application.Abstractions;

public interface IIdempotentOutboxConsumer
{
    string ConsumerName { get; }
    bool CanHandle(string eventType);

    Task HandleIdempotentlyAsync(OutboxEvent message, CancellationToken ct);
}
