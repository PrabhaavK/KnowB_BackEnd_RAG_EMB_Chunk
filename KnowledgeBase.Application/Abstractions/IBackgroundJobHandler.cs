using KnowledgeBase.Application.Jobs;

namespace KnowledgeBase.Application.Abstractions;

public interface IBackgroundJobHandler
{
    string JobType { get; }

    Task ExecuteAsync(
        JobLease lease,
        IJobProgressReporter progress,
        CancellationToken ct);
}
