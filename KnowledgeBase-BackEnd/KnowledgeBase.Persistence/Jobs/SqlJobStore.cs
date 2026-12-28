using System.Data;
using Dapper;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Domain.Enums;
using Microsoft.Data.SqlClient;

namespace KnowledgeBase.Persistence.Jobs;

/// <summary>Connection factory for Dapper (independent of the request DbContext).</summary>
public sealed class SqlConnectionFactory(string connectionString)
{
    /// <summary>Synchronous open, for framework callbacks that have no async overload (e.g. Data Protection).</summary>
    public SqlConnection Open()
    {
        var connection = new SqlConnection(connectionString);
        connection.Open();
        return connection;
    }

    public async Task<SqlConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        return connection;
    }
}

/// <summary>
/// SQL-backed durable queue. Every post-claim transition matches JobId + LeaseToken + Running, so a stale
/// worker (expired lease, reclaimed by another worker) can never finalize the job.
/// </summary>
public sealed class SqlJobStore(SqlConnectionFactory connections) : IJobStore
{
    public sealed record ClaimRow(long Id, long ProjectId, string Kind, long? DocumentVersionId, long? WorkflowRunId,
        Guid LeaseToken, int AttemptCount, int MaxAttempts, Guid RequestedByUserId);

    public async Task<ClaimedJob?> ClaimNextAsync(string workerId, int leaseSeconds, CancellationToken ct)
    {
        await using var c = await connections.OpenAsync(ct);
        var row = await c.QueryFirstOrDefaultAsync<ClaimRow>(new CommandDefinition("ops.usp_ClaimNextJob",
            new { WorkerId = workerId, LeaseSeconds = leaseSeconds }, commandType: CommandType.StoredProcedure, cancellationToken: ct));
        return row is null
            ? null
            : new ClaimedJob(row.Id, row.ProjectId, Enum.Parse<JobKind>(row.Kind), row.DocumentVersionId, row.WorkflowRunId,
                row.LeaseToken, row.AttemptCount, row.MaxAttempts, row.RequestedByUserId);
    }

    public async Task<LeaseStatus?> RenewAsync(long jobId, Guid leaseToken, int leaseSeconds, byte progressPercent, string? stage, CancellationToken ct)
    {
        const string sql = """
            UPDATE ops.Jobs
               SET LeaseUntilUtc = DATEADD(second, @LeaseSeconds, SYSUTCDATETIME()),
                   ProgressPercent = CASE WHEN @Progress > ProgressPercent THEN @Progress ELSE ProgressPercent END,
                   Stage = @Stage
            OUTPUT inserted.CancelRequested
             WHERE Id = @Id AND LeaseToken = @Token AND Status = 'Running';
            """;
        await using var c = await connections.OpenAsync(ct);
        var cancel = await c.QueryFirstOrDefaultAsync<bool?>(new CommandDefinition(sql,
            new { Id = jobId, Token = leaseToken, LeaseSeconds = leaseSeconds, Progress = (int)Math.Min((byte)100, progressPercent), Stage = Trim(stage, 80) },
            cancellationToken: ct));
        return cancel is null ? null : new LeaseStatus(cancel.Value);
    }

    public async Task<bool> CompleteAsync(long jobId, Guid leaseToken, CancellationToken ct)
    {
        const string sql = """
            UPDATE ops.Jobs
               SET Status = 'Succeeded', ProgressPercent = 100, Stage = 'Completed', CompletedUtc = SYSUTCDATETIME(),
                   LeaseToken = NULL, LeaseUntilUtc = NULL, ErrorCode = NULL
             WHERE Id = @Id AND LeaseToken = @Token AND Status = 'Running';
            """;
        return await ExecAsync(sql, new { Id = jobId, Token = leaseToken }, ct);
    }

    public async Task<bool> FailAsync(long jobId, Guid leaseToken, string errorCode, DateTime? retryAtUtc, CancellationToken ct)
    {
        const string sql = """
            UPDATE ops.Jobs
               SET Status = CASE WHEN @RetryAt IS NOT NULL AND AttemptCount < MaxAttempts THEN 'RetryScheduled' ELSE 'Failed' END,
                   AvailableUtc = COALESCE(@RetryAt, AvailableUtc),
                   CompletedUtc = CASE WHEN @RetryAt IS NOT NULL AND AttemptCount < MaxAttempts THEN NULL ELSE SYSUTCDATETIME() END,
                   ErrorCode = @Error, LeaseToken = NULL, LeaseUntilUtc = NULL, WorkerId = NULL
             WHERE Id = @Id AND LeaseToken = @Token AND Status = 'Running';
            """;
        return await ExecAsync(sql, new { Id = jobId, Token = leaseToken, Error = Trim(errorCode, 80), RetryAt = retryAtUtc }, ct);
    }

    public async Task<bool> MarkCancelledAsync(long jobId, Guid leaseToken, CancellationToken ct)
    {
        const string sql = """
            UPDATE ops.Jobs
               SET Status = 'Cancelled', CompletedUtc = SYSUTCDATETIME(), LeaseToken = NULL, LeaseUntilUtc = NULL, Stage = 'Cancelled'
             WHERE Id = @Id AND LeaseToken = @Token AND Status = 'Running';
            """;
        return await ExecAsync(sql, new { Id = jobId, Token = leaseToken }, ct);
    }

    public async Task<int> RecoverExpiredAsync(CancellationToken ct)
    {
        await using var c = await connections.OpenAsync(ct);
        return await c.ExecuteScalarAsync<int>(new CommandDefinition("ops.usp_RecoverExpiredJobs", commandType: CommandType.StoredProcedure, cancellationToken: ct));
    }

    private async Task<bool> ExecAsync(string sql, object args, CancellationToken ct)
    {
        await using var c = await connections.OpenAsync(ct);
        return await c.ExecuteAsync(new CommandDefinition(sql, args, cancellationToken: ct)) == 1;
    }

    private static string? Trim(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;
}
