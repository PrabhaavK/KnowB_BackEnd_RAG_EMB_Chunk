using KnowledgeBase.Domain.Enums;

namespace KnowledgeBase.Application.Jobs;

public sealed record JobProgressUpdate(
    Guid JobId,
    Guid ProjectId,
    BackgroundJobStatus Status,
    int ProgressPercent,
    DateTimeOffset UpdatedAtUtc);
