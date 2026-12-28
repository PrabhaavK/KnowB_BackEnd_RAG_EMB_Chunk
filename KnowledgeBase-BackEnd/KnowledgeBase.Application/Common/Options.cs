namespace KnowledgeBase.Application.Common;

public sealed class JobOptions
{
    public const string Section = "Jobs";
    public int PollSeconds { get; set; } = 2;
    public int LeaseSeconds { get; set; } = 60;
    public int MaxAttempts { get; set; } = 3;
    public int RetryBaseDelaySeconds { get; set; } = 5;
    public int RetryMaxDelaySeconds { get; set; } = 300;
    public int WorkerCount { get; set; } = 1;
}

public sealed class OutboxOptions
{
    public const string Section = "Outbox";
    public int PollSeconds { get; set; } = 2;
    public int LeaseSeconds { get; set; } = 60;
    public int BatchSize { get; set; } = 25;
    public int RetryBaseDelaySeconds { get; set; } = 5;
    public int RetryMaxDelaySeconds { get; set; } = 300;
}

public sealed class UploadOptions
{
    public const string Section = "Uploads";
    public long MaxFileBytes { get; set; } = 25 * 1024 * 1024;
}

public sealed class RetrievalOptions
{
    public const string Section = "Ai:Retrieval";
    public int TopK { get; set; } = 6;
    public double MinScore { get; set; } = 0.25;
    public int MaxContextCharacters { get; set; } = 14000;
    public int HistoryTurns { get; set; } = 6;
}

public static class RetryPolicy
{
    /// <summary>Exponential backoff: base * 2^(attempt-1), capped.</summary>
    public static TimeSpan Backoff(int attempt, int baseSeconds, int maxSeconds)
    {
        var exp = Math.Min(20, Math.Max(0, attempt - 1));
        var seconds = Math.Min(maxSeconds, baseSeconds * Math.Pow(2, exp));
        return TimeSpan.FromSeconds(Math.Max(1, seconds));
    }
}
