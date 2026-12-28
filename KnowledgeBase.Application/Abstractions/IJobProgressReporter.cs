namespace KnowledgeBase.Application.Abstractions;

public interface IJobProgressReporter
{
    Task ReportAsync(int progressPercent, CancellationToken ct);
}
