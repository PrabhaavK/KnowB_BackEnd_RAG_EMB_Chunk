using Dapper;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Persistence.Jobs;

namespace KnowledgeBase.Persistence.Queries;

/// <summary>Dapper parameterized read models. Callers pass server-authorized project ids only.</summary>
public sealed class ReportQueries(SqlConnectionFactory connections) : IReportQueries
{
    public async Task<IReadOnlyList<ProjectReadinessRow>> GetProjectReadinessAsync(IReadOnlyCollection<long> projectIds, CancellationToken ct)
    {
        if (projectIds.Count == 0) return [];
        await using var c = await connections.OpenAsync(ct);
        var rows = await c.QueryAsync<ProjectReadinessRow>(new CommandDefinition(
            """
            SELECT ProjectId, TotalDocuments, ReadyDocuments, FailedDocuments, CompletedKtSessions, OpenGaps, ResolvedGaps, ActiveMembers
            FROM core.vw_ProjectReadiness WHERE ProjectId IN @Ids
            """, new { Ids = projectIds.ToArray() }, cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<IReadOnlyList<DailyCountRow>> GetDailyQuestionsAsync(long projectId, DateTime fromUtc, CancellationToken ct)
    {
        await using var c = await connections.OpenAsync(ct);
        var rows = await c.QueryAsync<(DateTime Day, int Count)>(new CommandDefinition(
            """
            SELECT CAST(CreatedUtc AS date) AS Day, COUNT(*) AS [Count]
            FROM chat.Messages
            WHERE ProjectId = @ProjectId AND Role = 'User' AND CreatedUtc >= @From
            GROUP BY CAST(CreatedUtc AS date)
            ORDER BY Day
            """, new { ProjectId = projectId, From = fromUtc }, cancellationToken: ct));
        return rows.Select(r => new DailyCountRow(DateTime.SpecifyKind(r.Day, DateTimeKind.Utc), r.Count)).ToList();
    }

    public async Task<IReadOnlyList<AssessmentOutcomeRow>> GetAssessmentOutcomesAsync(long projectId, DateTime fromUtc, CancellationToken ct)
    {
        await using var c = await connections.OpenAsync(ct);
        var rows = await c.QueryAsync<(long AssessmentId, string Title, int Attempts, decimal? AverageScore, int Passed)>(new CommandDefinition(
            """
            SELECT a.Id AS AssessmentId, a.Title,
                   COUNT(t.Id) AS Attempts,
                   CAST(AVG(t.ScorePercent) AS decimal(5,2)) AS AverageScore,
                   SUM(CASE WHEN t.ScorePercent >= a.PassPercent THEN 1 ELSE 0 END) AS Passed
            FROM learn.Assessments a
            LEFT JOIN learn.Attempts t ON t.AssessmentId = a.Id AND t.Status = 'Scored' AND t.SubmittedUtc >= @From
            WHERE a.ProjectId = @ProjectId AND a.Status <> 'Draft'
            GROUP BY a.Id, a.Title
            ORDER BY a.Title
            """, new { ProjectId = projectId, From = fromUtc }, cancellationToken: ct));
        return rows.Select(r => new AssessmentOutcomeRow(r.AssessmentId, r.Title, r.Attempts, r.AverageScore, r.Passed)).ToList();
    }

    public async Task<IReadOnlyList<JobHealthRow>> GetJobHealthAsync(IReadOnlyCollection<long>? projectIds, CancellationToken ct)
    {
        await using var c = await connections.OpenAsync(ct);
        var sql = "SELECT ProjectId, Status, [Count], OldestCreatedUtc FROM ops.vw_JobHealth" +
                  (projectIds is null ? string.Empty : " WHERE ProjectId IN @Ids");
        var rows = await c.QueryAsync<(long ProjectId, string Status, int Count, DateTime? OldestCreatedUtc)>(new CommandDefinition(sql,
            new { Ids = projectIds?.ToArray() ?? [] }, cancellationToken: ct));
        return rows.Select(r => new JobHealthRow(r.ProjectId, r.Status, r.Count,
            r.OldestCreatedUtc is { } d ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : null)).ToList();
    }
}
