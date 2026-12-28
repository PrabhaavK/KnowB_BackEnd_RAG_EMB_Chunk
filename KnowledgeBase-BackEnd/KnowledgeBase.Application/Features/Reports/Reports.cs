using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Features.Projects;
using KnowledgeBase.Application.Security;
using KnowledgeBase.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Application.Features.Reports;

public sealed record ActivityItemDto(string Text, string Kind, long? ProjectId, string? ProjectName, DateTime OccurredUtc);

public sealed record DashboardDto(int ProjectCount, int DocumentCount, int ReadyDocumentCount, int OpenGaps, int HighPriorityGaps,
    int LearningPercent, string? NextTask, long? NextTaskPlanId, long? NextTaskProjectId, int ActivePlans, int PendingReviews,
    IReadOnlyList<ProjectSummaryDto> Projects, IReadOnlyList<ActivityItemDto> RecentActivity);

public sealed record ProjectReportDto(long ProjectId, string ProjectName, DateTime FromUtc, DateTime ToUtc,
    int TotalDocuments, int ReadyDocuments, int FailedDocuments, int ReadinessPercent,
    int CompletedKtSessions, int TotalKtSessions, int QuestionsAsked, int ActiveChatUsers, int ActiveMembers,
    IReadOnlyList<DailyCountRow> DailyQuestions, IReadOnlyList<AssessmentOutcomeRow> Assessments,
    decimal? AverageAssessmentScore, int OnboardingCompletionPercent,
    IReadOnlyDictionary<string, int> GapsBySeverity, IReadOnlyDictionary<string, int> GapsByStatus,
    IReadOnlyDictionary<string, int> DocumentsByCategory, int GroundedAnswerPercent);

public sealed record GetDashboardQuery : IQuery<DashboardDto>;

internal sealed class GetDashboardHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IDispatcher dispatcher)
    : IQueryHandler<GetDashboardQuery, DashboardDto>
{
    public async Task<DashboardDto> Handle(GetDashboardQuery q, CancellationToken ct)
    {
        var projects = (await dispatcher.Send(new ListMyProjectsQuery(new ListRequest(PageSize: 200)), ct)).Items;
        var ids = (await access.GetAccessibleProjectIdsAsync(ct)).ToList();
        var uid = user.UserId;

        var openGaps = await db.KnowledgeGaps.CountAsync(g => ids.Contains(g.ProjectId) && (g.Status == GapStatus.Open || g.Status == GapStatus.InProgress), ct);
        var highGaps = await db.KnowledgeGaps.CountAsync(g => ids.Contains(g.ProjectId) && (g.Status == GapStatus.Open || g.Status == GapStatus.InProgress) && g.Severity == GapSeverity.High, ct);
        var myPlans = await db.OnboardingPlans.AsNoTracking().Include(p => p.Tasks)
            .Where(p => ids.Contains(p.ProjectId) && p.AssignedUserId == uid && (p.Status == PlanStatus.Active || p.Status == PlanStatus.Completed))
            .ToListAsync(ct);
        var learning = myPlans.Count == 0 ? 0 : (int)Math.Round(myPlans.Average(p => p.ProgressPercent));
        var next = myPlans.Where(p => p.Status == PlanStatus.Active)
            .SelectMany(p => p.Tasks.Where(t => t.CompletedUtc == null).Select(t => new { p.Id, p.ProjectId, t.Ordinal, t.Title, p.DueUtc }))
            .OrderBy(x => x.DueUtc ?? DateTime.MaxValue).ThenBy(x => x.Ordinal).FirstOrDefault();
        // Sequential on purpose: DbContext is not thread-safe.
        var reviewable = new List<long>();
        foreach (var id in ids)
            if ((await access.TryGetAsync(id, uid, ct))?.Has(ProjectPermission.ReviewContent) == true) reviewable.Add(id);
        var pendingReviews = await db.GeneratedArtifacts.CountAsync(a => reviewable.Contains(a.ProjectId) && a.Status == ReviewStatus.Draft, ct);

        var audit = await db.AuditLogs.AsNoTracking()
            .Where(a => a.ProjectId != null && ids.Contains(a.ProjectId.Value) && a.Outcome == AuditOutcome.Success)
            .OrderByDescending(a => a.OccurredUtc).Take(40)
            .Select(a => new { a.Action, a.ProjectId, a.OccurredUtc })
            .ToListAsync(ct);
        var ready = await db.DocumentVersions.AsNoTracking()
            .Where(v => ids.Contains(v.ProjectId) && v.ReadyUtc != null && v.Document!.Category != "Transcript" && v.Document.Category != "Generated")
            .OrderByDescending(v => v.ReadyUtc).Take(6)
            .Select(v => new { v.ProjectId, v.Document!.Title, v.ReadyUtc })
            .ToListAsync(ct);
        var names = projects.ToDictionary(p => p.Id, p => p.Name);

        var activity = ready.Select(r => new ActivityItemDto($"{r.Title} indexed", "document", r.ProjectId, names.GetValueOrDefault(r.ProjectId), r.ReadyUtc!.Value))
            .Concat(audit.Select(a => (a, text: ActivityText(a.Action))).Where(x => x.text is not null)
                .Select(x => new ActivityItemDto(x.text!, "audit", x.a.ProjectId, names.GetValueOrDefault(x.a.ProjectId ?? 0), x.a.OccurredUtc)))
            .OrderByDescending(a => a.OccurredUtc).Take(10).ToList();

        return new DashboardDto(projects.Count, projects.Sum(p => p.DocumentCount), projects.Sum(p => p.ReadyDocumentCount), openGaps, highGaps,
            learning, next?.Title, next?.Id, next?.ProjectId, myPlans.Count(p => p.Status == PlanStatus.Active), pendingReviews,
            projects.Take(5).ToList(), activity);
    }

    private static string? ActivityText(string action) => action switch
    {
        "UploadDocument" => "Document uploaded",
        "RevokeDocument" => "Document revoked",
        "GenerateKtSummary" => "KT summary requested",
        "ReviewArtifact" => "Generated artifact reviewed",
        "GenerateArtifact" => "AI document generation started",
        "GeneratePlan" => "Onboarding plan requested",
        "GenerateAssessment" => "Assessment generation started",
        "ChangeAssessmentStatus" => "Assessment status changed",
        "SubmitAttempt" => "Assessment submitted",
        "RunGapAnalysis" => "Knowledge gap analysis started",
        "AddMember" => "Member added",
        "SaveKtSession" => "KT session saved",
        "SaveTranscript" => "Transcript added",
        "CreateProject" => "Project created",
        _ => null
    };
}

public sealed record GetProjectReportQuery(long ProjectId, DateTime? FromUtc, DateTime? ToUtc) : IQuery<ProjectReportDto>, IProjectScoped;

internal sealed class GetProjectReportHandler(IApplicationDbContext db, IProjectAccess access, IReportQueries reports)
    : IQueryHandler<GetProjectReportQuery, ProjectReportDto>
{
    public async Task<ProjectReportDto> Handle(GetProjectReportQuery q, CancellationToken ct)
    {
        await access.EnsureAsync(q.ProjectId, ProjectPermission.ViewReports, ct);
        var to = (q.ToUtc ?? DateTime.UtcNow).ToUniversalTime();
        var from = (q.FromUtc ?? to.AddDays(-30)).ToUniversalTime();
        if (from > to) (from, to) = (to, from);
        var pid = q.ProjectId;

        var name = await db.Projects.Where(p => p.Id == pid).Select(p => p.Name).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Project not found.");
        var readiness = (await reports.GetProjectReadinessAsync([pid], ct)).FirstOrDefault()
                        ?? new ProjectReadinessRow(pid, 0, 0, 0, 0, 0, 0, 0);
        var daily = await reports.GetDailyQuestionsAsync(pid, from, ct);
        var outcomes = await reports.GetAssessmentOutcomesAsync(pid, from, ct);

        var asked = await db.Messages.CountAsync(m => m.ProjectId == pid && m.Role == MessageRole.User && m.CreatedUtc >= from && m.CreatedUtc <= to, ct);
        var activeUsers = await db.Messages.Where(m => m.ProjectId == pid && m.Role == MessageRole.User && m.CreatedUtc >= from && m.CreatedUtc <= to)
            .Join(db.Conversations, m => m.ConversationId, c => c.Id, (m, c) => c.OwnerUserId).Distinct().CountAsync(ct);
        var answered = await db.Messages.CountAsync(m => m.ProjectId == pid && m.Role == MessageRole.Assistant && m.Status == MessageStatus.Completed && m.CreatedUtc >= from && m.CreatedUtc <= to, ct);
        var grounded = await db.Messages.CountAsync(m => m.ProjectId == pid && m.Role == MessageRole.Assistant && m.Status == MessageStatus.Completed && m.CreatedUtc >= from && m.CreatedUtc <= to && m.Citations.Any(), ct);

        var totalKt = await db.KtSessions.CountAsync(s => s.ProjectId == pid, ct);
        var plans = await db.OnboardingPlans.AsNoTracking().Include(p => p.Tasks).Where(p => p.ProjectId == pid && p.Status != PlanStatus.Cancelled && p.Status != PlanStatus.Draft).ToListAsync(ct);
        var gaps = await db.KnowledgeGaps.AsNoTracking().Where(g => g.ProjectId == pid).Select(g => new { g.Severity, g.Status }).ToListAsync(ct);
        var categories = await db.Documents.AsNoTracking().Where(d => d.ProjectId == pid && !d.IsRevoked)
            .GroupBy(d => d.Category).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);

        var scored = outcomes.Where(o => o.AverageScore != null && o.Attempts > 0).ToList();
        decimal? avg = scored.Count == 0 ? null : Math.Round(scored.Sum(o => o.AverageScore!.Value * o.Attempts) / scored.Sum(o => o.Attempts), 1);

        return new ProjectReportDto(pid, name, from, to, readiness.TotalDocuments, readiness.ReadyDocuments, readiness.FailedDocuments,
            readiness.TotalDocuments == 0 ? 0 : (int)Math.Round(readiness.ReadyDocuments * 100.0 / readiness.TotalDocuments),
            readiness.CompletedKtSessions, totalKt, asked, activeUsers, readiness.ActiveMembers, daily, outcomes, avg,
            plans.Count == 0 ? 0 : (int)Math.Round(plans.Average(p => p.ProgressPercent)),
            Enum.GetValues<GapSeverity>().ToDictionary(s => s.ToString(), s => gaps.Count(g => g.Severity == s && (g.Status == GapStatus.Open || g.Status == GapStatus.InProgress))),
            Enum.GetValues<GapStatus>().ToDictionary(s => s.ToString(), s => gaps.Count(g => g.Status == s)),
            categories.ToDictionary(c => c.Key, c => c.Count),
            answered == 0 ? 0 : (int)Math.Round(grounded * 100.0 / answered));
    }
}
