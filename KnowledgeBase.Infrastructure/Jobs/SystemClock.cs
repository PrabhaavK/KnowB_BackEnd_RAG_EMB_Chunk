using KnowledgeBase.Application.Abstractions;

namespace KnowledgeBase.Infrastructure.Jobs;

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
