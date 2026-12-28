using KnowledgeBase.Infrastructure.Jobs;

namespace KnowledgeBase.Tests.Jobs;

public sealed class OutboxOptionsTests
{
    [Fact]
    public void GetRetryDelay_UsesExponentialBackoffAndCapsAtMaximum()
    {
        var options = new OutboxOptions
        {
            RetryBaseDelaySeconds = 5,
            RetryMaxDelaySeconds = 20
        };

        Assert.Equal(TimeSpan.FromSeconds(5), options.GetRetryDelay(attemptCount: 1));
        Assert.Equal(TimeSpan.FromSeconds(10), options.GetRetryDelay(attemptCount: 2));
        Assert.Equal(TimeSpan.FromSeconds(20), options.GetRetryDelay(attemptCount: 3));
        Assert.Equal(TimeSpan.FromSeconds(20), options.GetRetryDelay(attemptCount: 5));
    }

    [Fact]
    public void IsValid_RejectsUnboundedBatchSize()
    {
        var options = new OutboxOptions { BatchSize = 1001 };

        Assert.False(options.IsValid());
    }
}
