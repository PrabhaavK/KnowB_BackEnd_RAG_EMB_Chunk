namespace KnowledgeBase.Domain.Enums;

public enum BackgroundJobStatus
{
    Queued,
    Running,
    RetryScheduled,
    Completed,
    Failed,
    Cancelled
}
