using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Security;
using KnowledgeBase.Domain.Entities.Projects;
using KnowledgeBase.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Application.Features.Projects;

// ───────────── DTOs ─────────────

public sealed record ProjectSummaryDto(long Id, string Code, string Name, string? Description, string Status, string MyRole,
    int DocumentCount, int ReadyDocumentCount, int MemberCount, int ReadinessPercent, DateTime UpdatedUtc);

public sealed record ProjectStatsDto(int Documents, int ReadyDocuments, int ProcessingDocuments, int FailedDocuments,
    int KtSessions, int CompletedKtSessions, int OpenGaps, int HighGaps, int PublishedAssessments, int ActivePlans,
    int Members, int MyConversations, int PendingReviews);

public sealed record RecentDocumentDto(long Id, string Title, string Status, DateTime UpdatedUtc);

public sealed record ProjectOverviewDto(long Id, string Code, string Name, string? Description, string Status, string MyRole,
    IReadOnlyList<string> Permissions, Guid OwnerUserId, string OwnerName, DateTime CreatedUtc, DateTime UpdatedUtc,
    ProjectStatsDto Stats, IReadOnlyList<RecentDocumentDto> RecentDocuments);

public sealed record MemberDto(Guid UserId, string Email, string DisplayName, string RoleCode, bool IsActive, DateTime JoinedUtc, DateTime? RevokedUtc);

public sealed record ProjectRoleDto(string Code, string Name, string Description, IReadOnlyList<string> Permissions);

// ───────────── Queries ─────────────

public sealed record ListMyProjectsQuery(ListRequest List, bool IncludeArchived = false) : IQuery<PagedResult<ProjectSummaryDto>>;

internal sealed class ProjectRow
{
    public long Id { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public ProjectStatus Status { get; init; }
    public string MyRole { get; init; } = "";
    public int DocumentCount { get; init; }
    public int ReadyDocumentCount { get; init; }
    public int MemberCount { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime UpdatedUtc { get; init; }
}

internal sealed class ListMyProjectsHandler(IApplicationDbContext db, ICurrentUser user)
    : IQueryHandler<ListMyProjectsQuery, PagedResult<ProjectSummaryDto>>
{
    internal static readonly ListSpec<ProjectRow> Spec = new ListSpec<ProjectRow>()
        .Column("code", x => x.Code).Column("name", x => x.Name).Column("status", x => x.Status).Column("myRole", x => x.MyRole)
        .Column("documentCount", x => x.DocumentCount).Column("readyDocumentCount", x => x.ReadyDocumentCount)
        .Column("memberCount", x => x.MemberCount).Column("createdUtc", x => x.CreatedUtc).Column("updatedUtc", x => x.UpdatedUtc)
        .Searchable(x => x.Name, x => x.Code, x => x.Description)
        .DefaultSort("-updatedUtc");

    public async Task<PagedResult<ProjectSummaryDto>> Handle(ListMyProjectsQuery q, CancellationToken ct)
    {
        var uid = user.UserId;
        var query = from m in db.ProjectMembers.AsNoTracking()
                    join p in db.Projects.AsNoTracking() on m.ProjectId equals p.Id
                    where m.UserId == uid && m.IsActive && (q.IncludeArchived || p.Status == ProjectStatus.Active)
                    select new ProjectRow
                    {
                        Id = p.Id, Code = p.Code, Name = p.Name, Description = p.Description, Status = p.Status, MyRole = m.RoleCode,
                        CreatedUtc = p.CreatedUtc, UpdatedUtc = p.UpdatedUtc,
                        DocumentCount = db.Documents.Count(d => d.ProjectId == p.Id && !d.IsRevoked
                            && d.Category != "Generated" && d.Category != "Transcript"),
                        ReadyDocumentCount = db.Documents.Count(d => d.ProjectId == p.Id && !d.IsRevoked
                            && d.Category != "Generated" && d.Category != "Transcript" && d.Versions.Any(v => v.IsPublished)),
                        MemberCount = db.ProjectMembers.Count(pm => pm.ProjectId == p.Id && pm.IsActive)
                    };

        var page = await Spec.ToPageAsync(query, q.List, ct);
        return page.Map(r => new ProjectSummaryDto(r.Id, r.Code, r.Name, r.Description, r.Status.ToString(), r.MyRole,
            r.DocumentCount, r.ReadyDocumentCount, r.MemberCount,
            r.DocumentCount == 0 ? 0 : (int)Math.Round(r.ReadyDocumentCount * 100.0 / r.DocumentCount), r.UpdatedUtc));
    }
}

public sealed record GetProjectOverviewQuery(long ProjectId) : IQuery<ProjectOverviewDto>, IProjectScoped;

internal sealed class GetProjectOverviewHandler(IApplicationDbContext db, IProjectAccess access, IUserDirectory users, ICurrentUser user)
    : IQueryHandler<GetProjectOverviewQuery, ProjectOverviewDto>
{
    public async Task<ProjectOverviewDto> Handle(GetProjectOverviewQuery q, CancellationToken ct)
    {
        var info = await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var p = await db.Projects.AsNoTracking().FirstOrDefaultAsync(x => x.Id == q.ProjectId, ct)
                ?? throw new NotFoundException("Project not found.");
        var pid = q.ProjectId;
        var uid = user.UserId;

        var knowledgeDocs = db.Documents.Where(d => d.ProjectId == pid && !d.IsRevoked && d.Category != "Generated" && d.Category != "Transcript");
        var stats = new ProjectStatsDto(
            Documents: await knowledgeDocs.CountAsync(ct),
            ReadyDocuments: await knowledgeDocs.CountAsync(d => d.Versions.Any(v => v.IsPublished), ct),
            ProcessingDocuments: await knowledgeDocs.CountAsync(d => d.Versions.Any(v => v.Status == DocumentStatus.Pending || v.Status == DocumentStatus.Processing), ct),
            FailedDocuments: await knowledgeDocs.CountAsync(d => d.Versions.OrderByDescending(v => v.VersionNo).Select(v => v.Status).FirstOrDefault() == DocumentStatus.Failed, ct),
            KtSessions: await db.KtSessions.CountAsync(s => s.ProjectId == pid, ct),
            CompletedKtSessions: await db.KtSessions.CountAsync(s => s.ProjectId == pid && s.Status == KtSessionStatus.Completed, ct),
            OpenGaps: await db.KnowledgeGaps.CountAsync(g => g.ProjectId == pid && (g.Status == GapStatus.Open || g.Status == GapStatus.InProgress), ct),
            HighGaps: await db.KnowledgeGaps.CountAsync(g => g.ProjectId == pid && (g.Status == GapStatus.Open || g.Status == GapStatus.InProgress) && g.Severity == GapSeverity.High, ct),
            PublishedAssessments: await db.Assessments.CountAsync(a => a.ProjectId == pid && a.Status == AssessmentStatus.Published, ct),
            ActivePlans: await db.OnboardingPlans.CountAsync(o => o.ProjectId == pid && o.Status == PlanStatus.Active, ct),
            Members: await db.ProjectMembers.CountAsync(m => m.ProjectId == pid && m.IsActive, ct),
            MyConversations: await db.Conversations.CountAsync(c => c.ProjectId == pid && c.OwnerUserId == uid && !c.IsArchived, ct),
            PendingReviews: await db.GeneratedArtifacts.CountAsync(a => a.ProjectId == pid && a.Status == ReviewStatus.Draft, ct));

        var recent = await knowledgeDocs.AsNoTracking()
            .OrderByDescending(d => d.Versions.Max(v => (DateTime?)v.CreatedUtc))
            .Take(5)
            .Select(d => new
            {
                d.Id, d.Title,
                Status = d.Versions.OrderByDescending(v => v.VersionNo).Select(v => (DocumentStatus?)v.Status).FirstOrDefault(),
                Updated = d.Versions.Max(v => (DateTime?)v.CreatedUtc)
            })
            .ToListAsync(ct);

        var owner = (await users.GetUsersAsync([p.OwnerUserId], ct)).GetValueOrDefault(p.OwnerUserId);
        return new ProjectOverviewDto(p.Id, p.Code, p.Name, p.Description, p.Status.ToString(), info.RoleCode,
            ProjectPermissionPolicy.PermissionsFor(info.RoleCode, info.ProjectArchived), p.OwnerUserId, owner?.DisplayName ?? "Unknown",
            p.CreatedUtc, p.UpdatedUtc, stats,
            recent.Select(r => new RecentDocumentDto(r.Id, r.Title, r.Status?.ToString() ?? "Pending", r.Updated ?? p.CreatedUtc)).ToList());
    }
}

public sealed record ListMembersQuery(long ProjectId, ListRequest List, bool IncludeRevoked = false) : IQuery<PagedResult<MemberDto>>, IProjectScoped;

internal sealed class ListMembersHandler(IApplicationDbContext db, IProjectAccess access, IUserDirectory users)
    : IQueryHandler<ListMembersQuery, PagedResult<MemberDto>>
{
    // Member names live in the identity store, so the (bounded) member list is merged in memory and then shaped.
    internal static readonly ListSpec<MemberDto> Spec = new ListSpec<MemberDto>()
        .Column("displayName", x => x.DisplayName).Column("email", x => x.Email).Column("roleCode", x => x.RoleCode)
        .Column("isActive", x => x.IsActive).Column("joinedUtc", x => x.JoinedUtc).Column("revokedUtc", x => x.RevokedUtc)
        .Searchable(x => x.DisplayName, x => x.Email)
        .DefaultSort("-isActive,displayName");

    public async Task<PagedResult<MemberDto>> Handle(ListMembersQuery q, CancellationToken ct)
    {
        await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var members = await db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == q.ProjectId && (q.IncludeRevoked || m.IsActive))
            .ToListAsync(ct);
        var directory = await users.GetUsersAsync(members.Select(m => m.UserId), ct);
        var rows = members
            .Select(m =>
            {
                var u = directory.GetValueOrDefault(m.UserId);
                return new MemberDto(m.UserId, u?.Email ?? "", u?.DisplayName ?? "Unknown user", m.RoleCode, m.IsActive, m.JoinedUtc, m.RevokedUtc);
            })
            .OrderByDescending(m => m.IsActive).ThenByDescending(m => ProjectRoleCodes.Rank(m.RoleCode)).ThenBy(m => m.DisplayName)
            .ToList();
        return await Spec.ToPageAsync(rows.AsQueryable(), q.List, ct);
    }
}

public sealed record ListProjectRolesQuery : IQuery<IReadOnlyList<ProjectRoleDto>>;

internal sealed class ListProjectRolesHandler(IApplicationDbContext db) : IQueryHandler<ListProjectRolesQuery, IReadOnlyList<ProjectRoleDto>>
{
    public async Task<IReadOnlyList<ProjectRoleDto>> Handle(ListProjectRolesQuery q, CancellationToken ct)
    {
        var roles = await db.ProjectRoles.AsNoTracking().ToListAsync(ct);
        return roles.OrderByDescending(r => ProjectRoleCodes.Rank(r.Code))
            .Select(r => new ProjectRoleDto(r.Code, r.Name, r.Description, ProjectPermissionPolicy.PermissionsFor(r.Code, false)))
            .ToList();
    }
}

// ───────────── Commands ─────────────

public sealed record CreateProjectCommand(string Code, string Name, string? Description) : ICommand<long>;

internal sealed class CreateProjectValidator : IValidator<CreateProjectCommand>
{
    public IEnumerable<(string Field, string Message)> Validate(CreateProjectCommand c)
    {
        if (string.IsNullOrWhiteSpace(c.Code)) yield return ("code", "Code is required.");
        else if (c.Code.Trim().Length > 40) yield return ("code", "Code must be at most 40 characters.");
        if (string.IsNullOrWhiteSpace(c.Name)) yield return ("name", "Name is required.");
        else if (c.Name.Trim().Length > 200) yield return ("name", "Name must be at most 200 characters.");
        if (c.Description?.Length > 2000) yield return ("description", "Description must be at most 2000 characters.");
    }
}

internal sealed class CreateProjectHandler(IApplicationDbContext db, ICurrentUser user, IClock clock)
    : ICommandHandler<CreateProjectCommand, long>
{
    public async Task<long> Handle(CreateProjectCommand c, CancellationToken ct)
    {
        if (!user.HasPermission(SystemPermissions.ProjectsCreate))
            throw new ForbiddenException("You are not permitted to create projects.");
        var code = c.Code.Trim().ToUpperInvariant();
        if (await db.Projects.AnyAsync(p => p.Code == code, ct))
            throw new ConflictException($"Project code '{code}' is already in use.");

        var project = Project.Create(code, c.Name, c.Description, user.UserId, clock.UtcNow);
        db.Projects.Add(project);
        await db.SaveChangesAsync(ct); // project + owner membership in one transaction
        return project.Id;
    }
}

public sealed record UpdateProjectCommand(long ProjectId, string Name, string? Description) : ICommand<Unit>, IProjectScoped;

internal sealed class UpdateProjectHandler(IApplicationDbContext db, IProjectAccess access, IClock clock)
    : ICommandHandler<UpdateProjectCommand, Unit>
{
    public async Task<Unit> Handle(UpdateProjectCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageProject, ct);
        var p = await db.Projects.FirstOrDefaultAsync(x => x.Id == c.ProjectId, ct) ?? throw new NotFoundException("Project not found.");
        p.Update(c.Name, c.Description, clock.UtcNow);
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record SetProjectArchivedCommand(long ProjectId, bool Archived) : ICommand<Unit>, IProjectScoped;

internal sealed class SetProjectArchivedHandler(IApplicationDbContext db, IProjectAccess access, IClock clock)
    : ICommandHandler<SetProjectArchivedCommand, Unit>
{
    public async Task<Unit> Handle(SetProjectArchivedCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageProject, ct);
        var p = await db.Projects.FirstOrDefaultAsync(x => x.Id == c.ProjectId, ct) ?? throw new NotFoundException("Project not found.");
        if (c.Archived) p.Archive(clock.UtcNow); else p.Restore(clock.UtcNow);
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record AddMemberCommand(long ProjectId, string Email, string RoleCode) : ICommand<Unit>, IProjectScoped;

internal sealed class AddMemberHandler(IApplicationDbContext db, IProjectAccess access, IUserDirectory users, IClock clock)
    : ICommandHandler<AddMemberCommand, Unit>
{
    public async Task<Unit> Handle(AddMemberCommand c, CancellationToken ct)
    {
        var me = await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageMembers, ct);
        MemberRules.EnsureCanAssign(me.RoleCode, c.RoleCode);
        var target = await users.FindByEmailAsync(c.Email.Trim(), ct);
        if (target is null || !target.IsActive)
            throw ValidationException.For("email", "No active account exists for this email address.");

        var p = await db.Projects.Include(x => x.Members).FirstOrDefaultAsync(x => x.Id == c.ProjectId, ct)
                ?? throw new NotFoundException("Project not found.");
        p.AddMember(target.Id, c.RoleCode, clock.UtcNow);
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record ChangeMemberRoleCommand(long ProjectId, Guid UserId, string RoleCode) : ICommand<Unit>, IProjectScoped;

internal sealed class ChangeMemberRoleHandler(IApplicationDbContext db, IProjectAccess access, IClock clock)
    : ICommandHandler<ChangeMemberRoleCommand, Unit>
{
    public async Task<Unit> Handle(ChangeMemberRoleCommand c, CancellationToken ct)
    {
        var me = await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageMembers, ct);
        var p = await db.Projects.Include(x => x.Members).FirstOrDefaultAsync(x => x.Id == c.ProjectId, ct)
                ?? throw new NotFoundException("Project not found.");
        var current = p.Members.FirstOrDefault(m => m.UserId == c.UserId && m.IsActive) ?? throw new NotFoundException("Member not found.");
        MemberRules.EnsureCanAssign(me.RoleCode, c.RoleCode);
        MemberRules.EnsureCanAssign(me.RoleCode, current.RoleCode);
        p.ChangeMemberRole(c.UserId, c.RoleCode, clock.UtcNow);
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record RevokeMemberCommand(long ProjectId, Guid UserId) : ICommand<Unit>, IProjectScoped;

internal sealed class RevokeMemberHandler(IApplicationDbContext db, IProjectAccess access, IClock clock)
    : ICommandHandler<RevokeMemberCommand, Unit>
{
    public async Task<Unit> Handle(RevokeMemberCommand c, CancellationToken ct)
    {
        var me = await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageMembers, ct);
        var p = await db.Projects.Include(x => x.Members).FirstOrDefaultAsync(x => x.Id == c.ProjectId, ct)
                ?? throw new NotFoundException("Project not found.");
        var current = p.Members.FirstOrDefault(m => m.UserId == c.UserId && m.IsActive) ?? throw new NotFoundException("Member not found.");
        MemberRules.EnsureCanAssign(me.RoleCode, current.RoleCode);
        p.RevokeMember(c.UserId, clock.UtcNow);
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

internal static class MemberRules
{
    /// <summary>Managers may manage Contributor/Learner/Viewer; only Owners may grant or change Owner/Manager.</summary>
    public static void EnsureCanAssign(string actorRole, string targetRole)
    {
        if (!ProjectRoleCodes.IsValid(targetRole)) throw ValidationException.For("roleCode", "Unknown project role.");
        if (actorRole == ProjectRoleCodes.Owner) return;
        if (ProjectRoleCodes.Rank(targetRole) >= ProjectRoleCodes.Rank(ProjectRoleCodes.Manager))
            throw new ForbiddenException("Only project owners can manage owners and managers.");
    }
}
