using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Features.Workflows;
using KnowledgeBase.Application.Security;
using KnowledgeBase.Domain.Entities.Onboarding;
using KnowledgeBase.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Application.Features.Onboarding;

public sealed record PlanListItemDto(long Id, string Title, Guid AssignedUserId, string AssignedTo, string Status, DateTime? DueUtc,
    int ProgressPercent, int TaskCount, int CompletedTasks, DateTime CreatedUtc);

public sealed record PlanTaskDto(long Id, int Ordinal, string Title, string Instructions, long? SourceVersionId, long? SourceDocumentId,
    string? SourceTitle, DateTime? CompletedUtc);

public sealed record PlanDetailDto(long Id, long ProjectId, string Title, Guid AssignedUserId, string AssignedTo, string Status,
    DateTime? DueUtc, int ProgressPercent, DateTime CreatedUtc, IReadOnlyList<PlanTaskDto> Tasks, long? GuideArtifactId,
    string? GuideStatus, bool CanManage, bool IsMine);

internal static class PlanRules
{
    public static void EnsureCanView(ProjectAccessInfo info, OnboardingPlan plan, Guid userId)
    {
        if (plan.AssignedUserId != userId && !info.Has(ProjectPermission.ManageOnboarding))
            throw new NotFoundException("Plan not found.");
    }
}

public sealed record ListPlansQuery(long ProjectId, ListRequest List, bool MineOnly) : IQuery<PagedResult<PlanListItemDto>>, IProjectScoped;

internal sealed class PlanRow
{
    public long Id { get; init; }
    public string Title { get; init; } = "";
    public Guid AssignedUserId { get; init; }
    public PlanStatus Status { get; init; }
    public DateTime? DueUtc { get; init; }
    public DateTime CreatedUtc { get; init; }
    public int TaskCount { get; init; }
    public int CompletedTasks { get; init; }
}

internal sealed class ListPlansHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IUserDirectory users)
    : IQueryHandler<ListPlansQuery, PagedResult<PlanListItemDto>>
{
    internal static readonly ListSpec<PlanRow> Spec = new ListSpec<PlanRow>()
        .Column("title", x => x.Title).Column("status", x => x.Status).Column("dueUtc", x => x.DueUtc).Column("createdUtc", x => x.CreatedUtc)
        .Column("taskCount", x => x.TaskCount).Column("completedTasks", x => x.CompletedTasks)
        .Searchable(x => x.Title)
        .DefaultSort("-createdUtc");

    public async Task<PagedResult<PlanListItemDto>> Handle(ListPlansQuery q, CancellationToken ct)
    {
        var info = await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var uid = user.UserId;
        var query = db.OnboardingPlans.AsNoTracking().Where(p => p.ProjectId == q.ProjectId);
        if (q.MineOnly || !info.Has(ProjectPermission.ManageOnboarding)) query = query.Where(p => p.AssignedUserId == uid);
        var rows = query.Select(p => new PlanRow
        {
            Id = p.Id, Title = p.Title, AssignedUserId = p.AssignedUserId, Status = p.Status, DueUtc = p.DueUtc, CreatedUtc = p.CreatedUtc,
            TaskCount = p.Tasks.Count, CompletedTasks = p.Tasks.Count(t => t.CompletedUtc != null)
        });
        var page = await Spec.ToPageAsync(rows, q.List, ct);
        var names = await users.GetUsersAsync(page.Items.Select(r => r.AssignedUserId), ct);
        return page.Map(r => new PlanListItemDto(r.Id, r.Title, r.AssignedUserId, names.GetValueOrDefault(r.AssignedUserId)?.DisplayName ?? "Unknown",
            r.Status.ToString(), r.DueUtc, r.TaskCount == 0 ? 0 : (int)Math.Round(r.CompletedTasks * 100.0 / r.TaskCount), r.TaskCount, r.CompletedTasks, r.CreatedUtc));
    }
}

public sealed record GetPlanQuery(long ProjectId, long PlanId) : IQuery<PlanDetailDto>, IProjectScoped;

internal sealed class GetPlanHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IUserDirectory users)
    : IQueryHandler<GetPlanQuery, PlanDetailDto>
{
    public async Task<PlanDetailDto> Handle(GetPlanQuery q, CancellationToken ct)
    {
        var info = await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var plan = await db.OnboardingPlans.AsNoTracking().Include(p => p.Tasks)
                       .FirstOrDefaultAsync(p => p.Id == q.PlanId && p.ProjectId == q.ProjectId, ct)
                   ?? throw new NotFoundException("Plan not found.");
        PlanRules.EnsureCanView(info, plan, user.UserId);

        var versionIds = plan.Tasks.Where(t => t.SourceVersionId != null).Select(t => t.SourceVersionId!.Value).Distinct().ToList();
        var sources = await db.DocumentVersions.AsNoTracking().Where(v => versionIds.Contains(v.Id) && !v.Document!.IsRevoked)
            .Select(v => new { v.Id, v.DocumentId, v.Document!.Title }).ToDictionaryAsync(v => v.Id, ct);

        var marker = $"\"planId\":{plan.Id}";
        var run = await db.WorkflowRuns.AsNoTracking()
            .Where(r => r.ProjectId == q.ProjectId && r.Kind == WorkflowKind.OnboardingGuide && r.ResultJson != null && (r.ResultJson.Contains(marker + ",") || r.ResultJson.Contains(marker + "}")))
            .OrderByDescending(r => r.Id).Select(r => (long?)r.Id).FirstOrDefaultAsync(ct);
        var guide = run is null ? null : await db.GeneratedArtifacts.AsNoTracking().Where(a => a.WorkflowRunId == run)
            .Select(a => new { a.Id, a.Status }).FirstOrDefaultAsync(ct);

        var name = (await users.GetUsersAsync([plan.AssignedUserId], ct)).GetValueOrDefault(plan.AssignedUserId)?.DisplayName ?? "Unknown";
        return new PlanDetailDto(plan.Id, plan.ProjectId, plan.Title, plan.AssignedUserId, name, plan.Status.ToString(), plan.DueUtc,
            plan.ProgressPercent, plan.CreatedUtc,
            plan.Tasks.OrderBy(t => t.Ordinal).Select(t =>
            {
                var s = t.SourceVersionId is { } sv ? sources.GetValueOrDefault(sv) : null;
                return new PlanTaskDto(t.Id, t.Ordinal, t.Title, t.Instructions, t.SourceVersionId, s?.DocumentId, s?.Title, t.CompletedUtc);
            }).ToList(),
            guide?.Id, guide?.Status.ToString(), info.Has(ProjectPermission.ManageOnboarding), plan.AssignedUserId == user.UserId);
    }
}

public sealed record GeneratePlanCommand(long ProjectId, Guid? AssignedUserId, string Title, string? Focus, DateTime? DueUtc,
    IReadOnlyList<long>? SourceDocumentIds) : ICommand<WorkflowStartedDto>, IProjectScoped;

internal sealed class GeneratePlanHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, WorkflowLauncher launcher)
    : ICommandHandler<GeneratePlanCommand, WorkflowStartedDto>
{
    public async Task<WorkflowStartedDto> Handle(GeneratePlanCommand c, CancellationToken ct)
    {
        var info = await access.EnsureAsync(c.ProjectId, ProjectPermission.View, ct);
        var assignee = c.AssignedUserId ?? user.UserId;
        if (assignee != user.UserId && !info.Has(ProjectPermission.ManageOnboarding))
            throw new ForbiddenException("Only managers can create plans for other members.");
        if (!await db.ProjectMembers.AnyAsync(m => m.ProjectId == c.ProjectId && m.UserId == assignee && m.IsActive, ct))
            throw ValidationException.For("assignedUserId", "The learner must be an active project member.");
        if (string.IsNullOrWhiteSpace(c.Title) || c.Title.Length > 200) throw ValidationException.For("title", "Title is required (max 200).");
        if (!await db.Documents.AnyAsync(d => d.ProjectId == c.ProjectId && !d.IsRevoked && d.Versions.Any(v => v.IsPublished), ct))
            throw ValidationException.For("sources", "The project has no Ready documents to build a plan from.");
        return await launcher.LaunchAsync(c.ProjectId, user.UserId, WorkflowKind.OnboardingGuide,
            new OnboardingInput(assignee, c.Title.Trim(), c.Focus, c.DueUtc?.ToUniversalTime(), c.SourceDocumentIds), ct);
    }
}

public sealed record ChangePlanStatusCommand(long ProjectId, long PlanId, string Action) : ICommand<Unit>, IProjectScoped;

internal sealed class ChangePlanStatusHandler(IApplicationDbContext db, IProjectAccess access) : ICommandHandler<ChangePlanStatusCommand, Unit>
{
    public async Task<Unit> Handle(ChangePlanStatusCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageOnboarding, ct);
        var plan = await db.OnboardingPlans.Include(p => p.Tasks).FirstOrDefaultAsync(p => p.Id == c.PlanId && p.ProjectId == c.ProjectId, ct)
                   ?? throw new NotFoundException("Plan not found.");
        switch (c.Action.ToLowerInvariant())
        {
            case "activate": plan.Activate(); break;
            case "cancel": plan.Cancel(); break;
            default: throw ValidationException.For("action", "Action must be activate or cancel.");
        }
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record SetPlanTaskCompletionCommand(long ProjectId, long PlanId, long TaskId, bool Completed) : ICommand<int>, IProjectScoped;

internal sealed class SetPlanTaskCompletionHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IClock clock)
    : ICommandHandler<SetPlanTaskCompletionCommand, int>
{
    public async Task<int> Handle(SetPlanTaskCompletionCommand c, CancellationToken ct)
    {
        var info = await access.EnsureAsync(c.ProjectId, ProjectPermission.View, ct);
        var plan = await db.OnboardingPlans.Include(p => p.Tasks).FirstOrDefaultAsync(p => p.Id == c.PlanId && p.ProjectId == c.ProjectId, ct)
                   ?? throw new NotFoundException("Plan not found.");
        PlanRules.EnsureCanView(info, plan, user.UserId);
        if (c.Completed) plan.CompleteTask(c.TaskId, clock.UtcNow); else plan.ReopenTask(c.TaskId);
        await db.SaveChangesAsync(ct);
        return plan.ProgressPercent;
    }
}

public sealed record AddPlanTaskCommand(long ProjectId, long PlanId, string Title, string Instructions, long? SourceVersionId) : ICommand<long>, IProjectScoped;

internal sealed class AddPlanTaskHandler(IApplicationDbContext db, IProjectAccess access) : ICommandHandler<AddPlanTaskCommand, long>
{
    public async Task<long> Handle(AddPlanTaskCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageOnboarding, ct);
        var plan = await db.OnboardingPlans.Include(p => p.Tasks).FirstOrDefaultAsync(p => p.Id == c.PlanId && p.ProjectId == c.ProjectId, ct)
                   ?? throw new NotFoundException("Plan not found.");
        if (c.SourceVersionId is { } sv && !await db.DocumentVersions.AnyAsync(v => v.Id == sv && v.ProjectId == c.ProjectId, ct))
            throw ValidationException.For("sourceVersionId", "Source must belong to this project.");
        var task = plan.AddTask(c.Title, c.Instructions, c.SourceVersionId);
        await db.SaveChangesAsync(ct);
        return task.Id;
    }
}
