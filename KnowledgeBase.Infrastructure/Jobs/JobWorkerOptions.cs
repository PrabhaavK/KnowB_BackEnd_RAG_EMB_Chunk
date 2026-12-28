namespace KnowledgeBase.Infrastructure.Jobs;

public sealed class JobWorkerOptions
{
    public const string SectionName = "Jobs";

    public int PollSeconds { get; set; } = 2;
    public int LeaseSeconds { get; set; } = 60;
    public int MaxAttempts { get; set; } = 3;
    public int RetryBaseDelaySeconds { get; set; } = 5;
    public int RetryMaxDelaySeconds { get; set; } = 300;

    public bool IsValid()
    {
        return PollSeconds > 0
            && LeaseSeconds >= 3
            && MaxAttempts > 0
            && RetryBaseDelaySeconds > 0
            && RetryMaxDelaySeconds >= RetryBaseDelaySeconds;
    }

    public TimeSpan GetRetryDelay(int attemptCount)
    {
        var exponent = Math.Max(0, attemptCount - 1);
        var seconds = Math.Min(
            RetryMaxDelaySeconds,
            RetryBaseDelaySeconds * Math.Pow(2, exponent));
        return TimeSpan.FromSeconds(seconds);
    }
}
