namespace KnowledgeBase.Infrastructure.Jobs;

public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    public int PollSeconds { get; set; } = 2;
    public int LeaseSeconds { get; set; } = 60;
    public int BatchSize { get; set; } = 25;
    public int RetryBaseDelaySeconds { get; set; } = 5;
    public int RetryMaxDelaySeconds { get; set; } = 300;

    public bool IsValid()
    {
        return PollSeconds > 0
            && LeaseSeconds >= 3
            && BatchSize is > 0 and <= 1000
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
