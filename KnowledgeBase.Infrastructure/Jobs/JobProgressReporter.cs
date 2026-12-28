using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Application.Jobs;
using KnowledgeBase.Domain.Enums;

namespace KnowledgeBase.Infrastructure.Jobs;

internal sealed class JobProgressReporter(
    IJobStore jobStore,
    IJobProgressPublisher publisher,
    IClock clock,
    JobLease lease) : IJobProgressReporter
{
    public async Task ReportAsync(int progressPercent, CancellationToken ct)
    {
        var now = clock.UtcNow;
        if (!await jobStore.ReportProgressAsync(lease, now, progressPercent, ct))
        {
            throw new JobLeaseLostException();
        }

        await publisher.PublishAsync(
            new JobProgressUpdate(
                lease.JobId,
                lease.ProjectId,
                BackgroundJobStatus.Running,
                progressPercent,
                now),
            ct);
    }
}
