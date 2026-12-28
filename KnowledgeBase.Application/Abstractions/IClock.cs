namespace KnowledgeBase.Application.Abstractions;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
