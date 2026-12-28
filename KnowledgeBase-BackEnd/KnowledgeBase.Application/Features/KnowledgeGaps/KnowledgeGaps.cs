using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Features.Workflows;
using KnowledgeBase.Application.Security;
using KnowledgeBase.Domain.Entities.Workflows;
using KnowledgeBase.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Application.Features.KnowledgeGaps;

public sealed record GapDto(long Id, string Topic, string Description, string Severity, string Status, Guid? AssignedUserId,
    string? AssignedTo, string? ResolutionNote, DateTime CreatedUtc, DateTime? ResolvedUtc, long? WorkflowRunId);

public sealed record GapSummaryDto(int Open, int InProgress, int Resolved, int Dismissed, int High, int Medium, int Low);

public sealed record GapListDto(IReadOnlyList<GapDto> Items, int Page, int PageSize, int Total, GapSummaryDto Summary, IReadOnlyList<long> ActiveAnalysisRunIds)
{
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);
}

public sealed record ListGapsQuery(long ProjectId, ListRequest List) : IQuery<GapListDto>, IProjectScoped;

internal sealed class ListGapsHandler(IApplicationDbContext db, IProjectAccess access, IUserDirectory users) : IQueryHandler<ListGapsQuery, GapListDto>
{
    internal static readonly ListSpec<KnowledgeGap> Spec = new ListSpec<KnowledgeGap>()
        .Column("topic", x => x.Topic)
        .Column("severity", x => x.Severity, x => x.Severity == GapSeverity.High ? 3 : x.Severity == GapSeverity.Medium ? 2 : 1)
        .Column("status", x => x.Status, x => x.Status == GapStatus.Open ? 1 : x.Status == GapStatus.InProgress ? 2 : x.Status == GapStatus.Resolved ? 3 : 4)
        .Column("assignedUserId", x => x.AssignedUserId, sortable: false)
        .Column("createdUtc", x => x.CreatedUtc).Column("resolvedUtc", x => x.ResolvedUtc)
        .Searchable(x => x.Topic, x => x.Description)
        .DefaultSort("status,-severity,-createdUtc");

    public async Task<GapListDto> Handle(ListGapsQuery q, CancellationToken ct)
    {
        await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var scoped = db.KnowledgeGaps.AsNoTracking().Where(g => g.ProjectId == q.ProjectId);
        var page = await Spec.ToPageAsync(scoped, q.List, ct);

        var counts = await scoped.GroupBy(g => new { g.Status, g.Severity })
            .Select(g => new { g.Key.Status, g.Key.Severity, Count = g.Count() }).ToListAsync(ct);
        int Count(Func<GapStatus, GapSeverity, bool> f) => counts.Where(c => f(c.Status, c.Severity)).Sum(c => c.Count);
        static bool IsOpen(GapStatus s) => s is GapStatus.Open or GapStatus.InProgress;
        var summary = new GapSummaryDto(Count((s, _) => s == GapStatus.Open), Count((s, _) => s == GapStatus.InProgress),
            Count((s, _) => s == GapStatus.Resolved), Count((s, _) => s == GapStatus.Dismissed),
            Count((s, v) => IsOpen(s) && v == GapSeverity.High), Count((s, v) => IsOpen(s) && v == GapSeverity.Medium),
            Count((s, v) => IsOpen(s) && v == GapSeverity.Low));

        var active = await db.WorkflowRuns.AsNoTracking()
            .Where(r => r.ProjectId == q.ProjectId && r.Kind == WorkflowKind.GapAnalysis && (r.Status == WorkflowStatus.Pending || r.Status == WorkflowStatus.Running))
            .Select(r => r.Id).ToListAsync(ct);
        var names = await users.GetUsersAsync(page.Items.Where(g => g.AssignedUserId != null).Select(g => g.AssignedUserId!.Value), ct);
        var items = page.Items.Select(g => new GapDto(g.Id, g.Topic, g.Description, g.Severity.ToString(), g.Status.ToString(), g.AssignedUserId,
            g.AssignedUserId is { } a ? names.GetValueOrDefault(a)?.DisplayName : null, g.ResolutionNote, g.CreatedUtc, g.ResolvedUtc, g.WorkflowRunId)).ToList();
        return new GapListDto(items, page.Page, page.PageSize, page.Total, summary, active);
    }
}

public sealed record RunGapAnalysisCommand(long ProjectId, IReadOnlyList<string>? Topics) : ICommand<WorkflowStartedDto>, IProjectScoped;

internal sealed class RunGapAnalysisHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, WorkflowLauncher launcher)
    : ICommandHandler<RunGapAnalysisCommand, WorkflowStartedDto>
{
    public async Task<WorkflowStartedDto> Handle(RunGapAnalysisCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageGaps, ct);
        var topics = (c.Topics ?? []).Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToList();
        if (topics.Any(t => t.Length > 200)) throw ValidationException.For("topics", "Each topic must be at most 200 characters.");
        if (!await db.Documents.AnyAsync(d => d.ProjectId == c.ProjectId && !d.IsRevoked, ct))
            throw ValidationException.For("sources", "Upload project documents before running gap analysis.");
        return await launcher.LaunchAsync(c.ProjectId, user.UserId, WorkflowKind.GapAnalysis, new GapAnalysisInput(topics), ct);
    }
}

public sealed record CreateGapCommand(long ProjectId, string Topic, string Description, string Severity) : ICommand<long>, IProjectScoped;

internal sealed class CreateGapHandler(IApplicationDbContext db, IProjectAccess access, IClock clock) : ICommandHandler<CreateGapCommand, long>
{
    public async Task<long> Handle(CreateGapCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageGaps, ct);
        if (!Enum.TryParse<GapSeverity>(c.Severity, true, out var sev)) throw ValidationException.For("severity", "Severity must be Low, Medium or High.");
        var gap = KnowledgeGap.Create(c.ProjectId, null, c.Topic, c.Description, sev, clock.UtcNow);
        db.KnowledgeGaps.Add(gap);
        await db.SaveChangesAsync(ct);
        return gap.Id;
    }
}

public sealed record UpdateGapCommand(long ProjectId, long GapId, string Action, Guid? AssignedUserId, string? Severity, string? Note)
    : ICommand<Unit>, IProjectScoped;

/// <summary>assign | severity | resolve | dismiss | reopen. Resolution requires human-supplied evidence.</summary>
internal sealed class UpdateGapHandler(IApplicationDbContext db, IProjectAccess access, IClock clock) : ICommandHandler<UpdateGapCommand, Unit>
{
    public async Task<Unit> Handle(UpdateGapCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageGaps, ct);
        var gap = await db.KnowledgeGaps.FirstOrDefaultAsync(g => g.Id == c.GapId && g.ProjectId == c.ProjectId, ct)
                  ?? throw new NotFoundException("Gap not found.");
        switch (c.Action.ToLowerInvariant())
        {
            case "assign":
                if (c.AssignedUserId is { } uid && !await db.ProjectMembers.AnyAsync(m => m.ProjectId == c.ProjectId && m.UserId == uid && m.IsActive, ct))
                    throw ValidationException.For("assignedUserId", "Assignee must be an active project member.");
                gap.Assign(c.AssignedUserId);
                break;
            case "severity":
                if (!Enum.TryParse<GapSeverity>(c.Severity, true, out var sev)) throw ValidationException.For("severity", "Unknown severity.");
                gap.ChangeSeverity(sev);
                break;
            case "resolve": gap.Resolve(c.Note ?? string.Empty, clock.UtcNow); break;
            case "dismiss": gap.Dismiss(c.Note, clock.UtcNow); break;
            case "reopen": gap.Reopen(); break;
            default: throw ValidationException.For("action", "Unknown action.");
        }
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}
