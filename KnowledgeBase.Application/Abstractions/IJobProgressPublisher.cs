using KnowledgeBase.Application.Jobs;

namespace KnowledgeBase.Application.Abstractions;

public interface IJobProgressPublisher
{
    Task PublishAsync(JobProgressUpdate progress, CancellationToken ct);
}
