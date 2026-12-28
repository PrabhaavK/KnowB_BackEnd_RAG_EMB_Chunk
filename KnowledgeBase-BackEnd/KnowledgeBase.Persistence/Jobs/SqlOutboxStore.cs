using Dapper;

namespace KnowledgeBase.Persistence.Jobs;

public sealed record OutboxMessage(long Id, long ProjectId, string EventType, string PayloadJson, int Attempts, Guid LeaseToken);

/// <summary>Lease-based outbox delivery. The event Id is the consumer deduplication key.</summary>
public sealed class SqlOutboxStore(SqlConnectionFactory connections)
{
    public async Task<IReadOnlyList<OutboxMessage>> ClaimBatchAsync(int batchSize, int leaseSeconds, CancellationToken ct)
    {
        const string sql = """
            ;WITH batch AS (
                SELECT TOP (@Batch) *
                FROM ops.OutboxEvents WITH (UPDLOCK, READPAST, ROWLOCK)
                WHERE PublishedUtc IS NULL AND AvailableUtc <= SYSUTCDATETIME()
                  AND (LeaseUntilUtc IS NULL OR LeaseUntilUtc < SYSUTCDATETIME())
                ORDER BY AvailableUtc, Id
            )
            UPDATE batch SET LeaseToken = @Token, LeaseUntilUtc = DATEADD(second, @Lease, SYSUTCDATETIME())
            OUTPUT inserted.Id, inserted.ProjectId, inserted.EventType, inserted.PayloadJson, inserted.Attempts, inserted.LeaseToken;
            """;
        await using var c = await connections.OpenAsync(ct);
        var rows = await c.QueryAsync<OutboxMessage>(new CommandDefinition(sql,
            new { Batch = batchSize, Lease = leaseSeconds, Token = Guid.NewGuid() }, cancellationToken: ct));
        return rows.ToList();
    }

    public async Task MarkPublishedAsync(long id, Guid leaseToken, CancellationToken ct)
    {
        await using var c = await connections.OpenAsync(ct);
        await c.ExecuteAsync(new CommandDefinition(
            "UPDATE ops.OutboxEvents SET PublishedUtc = SYSUTCDATETIME(), LeaseToken = NULL, LeaseUntilUtc = NULL WHERE Id = @Id AND LeaseToken = @Token",
            new { Id = id, Token = leaseToken }, cancellationToken: ct));
    }

    public async Task MarkFailedAsync(long id, Guid leaseToken, DateTime retryAtUtc, CancellationToken ct)
    {
        await using var c = await connections.OpenAsync(ct);
        await c.ExecuteAsync(new CommandDefinition(
            "UPDATE ops.OutboxEvents SET Attempts = Attempts + 1, AvailableUtc = @RetryAt, LeaseToken = NULL, LeaseUntilUtc = NULL WHERE Id = @Id AND LeaseToken = @Token",
            new { Id = id, Token = leaseToken, RetryAt = retryAtUtc }, cancellationToken: ct));
    }
}
