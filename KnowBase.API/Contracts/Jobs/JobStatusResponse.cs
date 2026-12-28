using KnowledgeBase.Domain.Entities;
using KnowledgeBase.Domain.Enums;

namespace KnowBase.API.Contracts.Jobs;

public sealed record JobStatusResponse(
    Guid Id,
    Guid ProjectId,
    string JobType,
    BackgroundJobStatus Status,
    int ProgressPercent,
    int AttemptCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    string? LastError)
{
    public static JobStatusResponse From(BackgroundJob job)
    {
        return new JobStatusResponse(
            job.Id,
            job.ProjectId,
            job.JobType,
            job.Status,
            job.ProgressPercent,
            job.AttemptCount,
            job.CreatedAtUtc,
            job.UpdatedAtUtc,
            job.CompletedAtUtc,
            job.LastError);
    }
}
