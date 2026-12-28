using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Security;
using KnowledgeBase.Domain.Entities.Projects;
using KnowledgeBase.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KnowledgeBase.Application.Features.Projects;

// Project catalog + access-request workflow:
//  1. Every signed-in user sees the catalog of active projects (name, description, size — never content).
//  2. A user requests access (Viewer/Learner/Contributor) with an optional message.
//  3. A project Owner/Manager — or a platform admin with users.manage — approves or rejects.
//  4. Approval creates (or reactivates) the membership; only then can the user chat with the project's KT knowledge.

// ───────────── DTOs ─────────────

/// <summary>A project as seen in the catalog. <c>MyRole</c> is null when the caller is not a member.</summary>
public sealed record ProjectCatalogItemDto(long Id, string Code, string Name, string? Description, int DocumentCount, int MemberCount,
    int KtSessionCount, string? MyRole, string? MyRequestStatus, long? MyRequestId, DateTime UpdatedUtc);

public sealed record AccessRequestDto(long Id, long ProjectId, string ProjectCode, string ProjectName, Guid UserId, string UserName,
    string UserEmail, string RequestedRole, string? Message, string Status, DateTime CreatedUtc, DateTime? DecidedUtc,
    string? DecidedBy, string? DecisionNote);

public sealed record AccessSummaryDto(int MyProjects, int AvailableProjects, int MyPendingRequests, int RequestsAwaitingMyDecision);

// ───────────── Catalog ─────────────

public sealed record ListProjectCatalogQuery(ListRequest List, bool OnlyNotJoined = false) : IQuery<PagedResult<ProjectCatalogItemDto>>;

internal sealed class CatalogRow
{
    public long Id { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public int DocumentCount { get; init; }
    public int MemberCount { get; init; }
    public int KtSessionCount { get; init; }
    public string? MyRole { get; init; }
    public AccessRequestStatus? MyRequestStatus { get; init; }
    public long? MyRequestId { get; init; }
    public bool IsMember { get; init; }
    public DateTime UpdatedUtc { get; init; }
}

internal sealed class ListProjectCatalogHandler(IApplicationDbContext db, ICurrentUser user)
    : IQueryHandler<ListProjectCatalogQuery, PagedResult<ProjectCatalogItemDto>>
{
    internal static readonly ListSpec<CatalogRow> Spec = new ListSpec<CatalogRow>()
        .Column("code", x => x.Code).Column("name", x => x.Name).Column("documentCount", x => x.DocumentCount)
        .Column("memberCount", x => x.MemberCount).Column("ktSessionCount", x => x.KtSessionCount)
        .Column("myRole", x => x.MyRole).Column("myRequestStatus", x => x.MyRequestStatus).Column("isMember", x => x.IsMember)
        .Column("updatedUtc", x => x.UpdatedUtc)
        .Searchable(x => x.Name, x => x.Code, x => x.Description)
        .DefaultSort("-isMember,name");

    public async Task<PagedResult<ProjectCatalogItemDto>> Handle(ListProjectCatalogQuery q, CancellationToken ct)
    {
        var uid = user.UserId;
        var query = db.Projects.AsNoTracking().Where(p => p.Status == ProjectStatus.Active)
            .Select(p => new CatalogRow
            {
                Id = p.Id, Code = p.Code, Name = p.Name, Description = p.Description, UpdatedUtc = p.UpdatedUtc,
                DocumentCount = db.Documents.Count(d => d.ProjectId == p.Id && !d.IsRevoked && d.Category != "Generated" && d.Category != "Transcript"),
                MemberCount = db.ProjectMembers.Count(m => m.ProjectId == p.Id && m.IsActive),
                KtSessionCount = db.KtSessions.Count(s => s.ProjectId == p.Id),
                MyRole = db.ProjectMembers.Where(m => m.ProjectId == p.Id && m.UserId == uid && m.IsActive).Select(m => m.RoleCode).FirstOrDefault(),
                IsMember = db.ProjectMembers.Any(m => m.ProjectId == p.Id && m.UserId == uid && m.IsActive),
                MyRequestStatus = db.ProjectAccessRequests.Where(r => r.ProjectId == p.Id && r.UserId == uid)
                    .OrderByDescending(r => r.Id).Select(r => (AccessRequestStatus?)r.Status).FirstOrDefault(),
                MyRequestId = db.ProjectAccessRequests.Where(r => r.ProjectId == p.Id && r.UserId == uid)
                    .OrderByDescending(r => r.Id).Select(r => (long?)r.Id).FirstOrDefault()
            });
        if (q.OnlyNotJoined) query = query.Where(x => !x.IsMember);

        var page = await Spec.ToPageAsync(query, q.List, ct);
        return page.Map(r => new ProjectCatalogItemDto(r.Id, r.Code, r.Name, r.Description, r.DocumentCount, r.MemberCount, r.KtSessionCount,
            r.MyRole, r.IsMember ? null : r.MyRequestStatus?.ToString(), r.IsMember ? null : r.MyRequestId, r.UpdatedUtc));
    }
}

// ───────────── Summary (dashboard / login landing) ─────────────

public sealed record GetAccessSummaryQuery : IQuery<AccessSummaryDto>;

internal sealed class GetAccessSummaryHandler(IApplicationDbContext db, ICurrentUser user) : IQueryHandler<GetAccessSummaryQuery, AccessSummaryDto>
{
    public async Task<AccessSummaryDto> Handle(GetAccessSummaryQuery q, CancellationToken ct)
    {
        var uid = user.UserId;
        var mine = await (from m in db.ProjectMembers.AsNoTracking()
                          join p in db.Projects.AsNoTracking() on m.ProjectId equals p.Id
                          where m.UserId == uid && m.IsActive && p.Status == ProjectStatus.Active
                          select m.ProjectId).CountAsync(ct);
        var total = await db.Projects.CountAsync(p => p.Status == ProjectStatus.Active, ct);
        var myPending = await db.ProjectAccessRequests.CountAsync(r => r.UserId == uid && r.Status == AccessRequestStatus.Pending, ct);
        var decidable = await AccessRequestRules.DecidableQuery(db, user)
            .CountAsync(r => r.Status == AccessRequestStatus.Pending, ct);
        return new AccessSummaryDto(mine, Math.Max(0, total - mine), myPending, decidable);
    }
}

// ───────────── Request / cancel ─────────────

public sealed record RequestProjectAccessCommand(long ProjectId, string? RequestedRole, string? Message) : ICommand<long>;

internal sealed class RequestProjectAccessValidator : IValidator<RequestProjectAccessCommand>
{
    public IEnumerable<(string Field, string Message)> Validate(RequestProjectAccessCommand c)
    {
        if (c.Message is { Length: > 1000 }) yield return ("message", "Message must be at most 1000 characters.");
    }
}

internal sealed class RequestProjectAccessHandler(IApplicationDbContext db, ICurrentUser user, IClock clock, IUserDirectory users,
    IEmailSender email, ILogger<RequestProjectAccessHandler> logger) : ICommandHandler<RequestProjectAccessCommand, long>
{
    public async Task<long> Handle(RequestProjectAccessCommand c, CancellationToken ct)
    {
        var uid = user.UserId;
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == c.ProjectId && p.Status == ProjectStatus.Active, ct)
                      ?? throw new NotFoundException("Project not found.");
        if (await db.ProjectMembers.AnyAsync(m => m.ProjectId == c.ProjectId && m.UserId == uid && m.IsActive, ct))
            throw new ConflictException("You are already a member of this project.");
        if (await db.ProjectAccessRequests.AnyAsync(r => r.ProjectId == c.ProjectId && r.UserId == uid && r.Status == AccessRequestStatus.Pending, ct))
            throw new ConflictException("You already have a pending request for this project.");

        var request = ProjectAccessRequest.Create(c.ProjectId, uid, c.RequestedRole, c.Message, clock.UtcNow);
        db.ProjectAccessRequests.Add(request);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { throw new ConflictException("You already have a pending request for this project."); }

        await NotifyApproversAsync(project.Id, project.Name, ct);
        return request.Id;
    }

    private async Task NotifyApproversAsync(long projectId, string projectName, CancellationToken ct)
    {
        try
        {
            var approverIds = await db.ProjectMembers.AsNoTracking()
                .Where(m => m.ProjectId == projectId && m.IsActive && (m.RoleCode == ProjectRoleCodes.Owner || m.RoleCode == ProjectRoleCodes.Manager))
                .Select(m => m.UserId).ToListAsync(ct);
            var directory = await users.GetUsersAsync(approverIds.Append(user.UserId), ct);
            var requester = directory.GetValueOrDefault(user.UserId)?.DisplayName ?? "A user";
            foreach (var id in approverIds)
                if (directory.GetValueOrDefault(id) is { IsActive: true } approver)
                    await email.SendAsync(approver.Email, $"Access request for {projectName}",
                        $"<p>{System.Net.WebUtility.HtmlEncode(requester)} requested access to <b>{System.Net.WebUtility.HtmlEncode(projectName)}</b>.</p>" +
                        "<p>Open KnowledgeHub AI → Access requests to approve or reject it.</p>", ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Notification is best effort; the request itself is already stored.
            logger.LogWarning(ex, "Could not notify approvers of project {ProjectId}", projectId);
        }
    }
}

public sealed record CancelAccessRequestCommand(long RequestId) : ICommand<Unit>;

internal sealed class CancelAccessRequestHandler(IApplicationDbContext db, ICurrentUser user, IClock clock) : ICommandHandler<CancelAccessRequestCommand, Unit>
{
    public async Task<Unit> Handle(CancelAccessRequestCommand c, CancellationToken ct)
    {
        var request = await db.ProjectAccessRequests.FirstOrDefaultAsync(r => r.Id == c.RequestId && r.UserId == user.UserId, ct)
                      ?? throw new NotFoundException("Request not found.");
        request.Cancel(user.UserId, clock.UtcNow);
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

// ───────────── Review ─────────────

internal static class AccessRequestRules
{
    /// <summary>Requests the current user may decide: all for platform admins, otherwise projects they own/manage.</summary>
    public static IQueryable<ProjectAccessRequest> DecidableQuery(IApplicationDbContext db, ICurrentUser user)
    {
        if (user.HasPermission(SystemPermissions.UsersManage)) return db.ProjectAccessRequests.AsNoTracking();
        var uid = user.UserId;
        var managed = db.ProjectMembers.Where(m => m.UserId == uid && m.IsActive
                                                   && (m.RoleCode == ProjectRoleCodes.Owner || m.RoleCode == ProjectRoleCodes.Manager))
            .Select(m => m.ProjectId);
        return db.ProjectAccessRequests.AsNoTracking().Where(r => managed.Contains(r.ProjectId));
    }
}

internal sealed class AccessRequestRow
{
    public long Id { get; init; }
    public long ProjectId { get; init; }
    public string ProjectCode { get; init; } = "";
    public string ProjectName { get; init; } = "";
    public Guid UserId { get; init; }
    public string RequestedRole { get; init; } = "";
    public string? Message { get; init; }
    public AccessRequestStatus Status { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime? DecidedUtc { get; init; }
    public Guid? DecidedByUserId { get; init; }
    public string? DecisionNote { get; init; }
}

/// <param name="Scope">"decide" = requests I can approve (default); "mine" = my own requests.</param>
public sealed record ListAccessRequestsQuery(ListRequest List, string Scope = "decide") : IQuery<PagedResult<AccessRequestDto>>;

internal sealed class ListAccessRequestsHandler(IApplicationDbContext db, ICurrentUser user, IUserDirectory users)
    : IQueryHandler<ListAccessRequestsQuery, PagedResult<AccessRequestDto>>
{
    internal static readonly ListSpec<AccessRequestRow> Spec = new ListSpec<AccessRequestRow>()
        .Column("projectId", x => x.ProjectId).Column("projectName", x => x.ProjectName).Column("projectCode", x => x.ProjectCode)
        .Column("requestedRole", x => x.RequestedRole)
        .Column("status", x => x.Status, x => x.Status == AccessRequestStatus.Pending ? 0 : 1)
        .Column("createdUtc", x => x.CreatedUtc).Column("decidedUtc", x => x.DecidedUtc)
        .Searchable(x => x.ProjectName, x => x.ProjectCode, x => x.Message)
        .DefaultSort("status,-createdUtc");

    public async Task<PagedResult<AccessRequestDto>> Handle(ListAccessRequestsQuery q, CancellationToken ct)
    {
        var source = q.Scope.Equals("mine", StringComparison.OrdinalIgnoreCase)
            ? db.ProjectAccessRequests.AsNoTracking().Where(r => r.UserId == user.UserId)
            : AccessRequestRules.DecidableQuery(db, user);
        var query = from r in source
                    join p in db.Projects.AsNoTracking() on r.ProjectId equals p.Id
                    select new AccessRequestRow
                    {
                        Id = r.Id, ProjectId = r.ProjectId, ProjectCode = p.Code, ProjectName = p.Name, UserId = r.UserId,
                        RequestedRole = r.RequestedRoleCode, Message = r.Message, Status = r.Status, CreatedUtc = r.CreatedUtc,
                        DecidedUtc = r.DecidedUtc, DecidedByUserId = r.DecidedByUserId, DecisionNote = r.DecisionNote
                    };
        var page = await Spec.ToPageAsync(query, q.List, ct);
        var names = await users.GetUsersAsync(page.Items.Select(r => r.UserId)
            .Concat(page.Items.Where(r => r.DecidedByUserId != null).Select(r => r.DecidedByUserId!.Value)), ct);
        return page.Map(r =>
        {
            var u = names.GetValueOrDefault(r.UserId);
            return new AccessRequestDto(r.Id, r.ProjectId, r.ProjectCode, r.ProjectName, r.UserId, u?.DisplayName ?? "Unknown user", u?.Email ?? "",
                r.RequestedRole, r.Message, r.Status.ToString(), r.CreatedUtc, r.DecidedUtc,
                r.DecidedByUserId is { } d ? names.GetValueOrDefault(d)?.DisplayName : null, r.DecisionNote);
        });
    }
}

/// <param name="Role">Role to grant on approval; defaults to the requested role.</param>
public sealed record DecideAccessRequestCommand(long RequestId, bool Approve, string? Role, string? Note) : ICommand<Unit>;

internal sealed class DecideAccessRequestHandler(IApplicationDbContext db, ICurrentUser user, IProjectAccess access, IClock clock,
    IUserDirectory users, IEmailSender email, ILogger<DecideAccessRequestHandler> logger) : ICommandHandler<DecideAccessRequestCommand, Unit>
{
    public async Task<Unit> Handle(DecideAccessRequestCommand c, CancellationToken ct)
    {
        var request = await db.ProjectAccessRequests.FirstOrDefaultAsync(r => r.Id == c.RequestId, ct)
                      ?? throw new NotFoundException("Request not found.");

        var isAdmin = user.HasPermission(SystemPermissions.UsersManage);
        var mine = isAdmin ? null : await access.TryGetAsync(request.ProjectId, user.UserId, ct);
        if (!isAdmin && mine?.Has(ProjectPermission.ManageMembers) != true)
            throw new ForbiddenException("Only project owners/managers or administrators can decide access requests.");

        var now = clock.UtcNow;
        var project = await db.Projects.Include(p => p.Members).FirstOrDefaultAsync(p => p.Id == request.ProjectId, ct)
                      ?? throw new NotFoundException("Project not found.");
        if (c.Approve)
        {
            var role = string.IsNullOrWhiteSpace(c.Role) ? request.RequestedRoleCode : c.Role.Trim();
            if (!ProjectRoleCodes.IsValid(role)) throw ValidationException.For("role", "Unknown project role.");
            if (mine is not null) MemberRules.EnsureCanAssign(mine.RoleCode, role);
            var target = (await users.GetUsersAsync([request.UserId], ct)).GetValueOrDefault(request.UserId);
            if (target is not { IsActive: true }) throw new ConflictException("The requesting account is not active.");

            var existing = project.Members.FirstOrDefault(m => m.UserId == request.UserId);
            if (existing is { IsActive: true }) { /* already a member — just close the request */ }
            else project.AddMember(request.UserId, role, now);
            request.Approve(user.UserId, c.Note, now);
        }
        else
        {
            request.Reject(user.UserId, c.Note, now);
        }
        await db.SaveChangesAsync(ct);
        await NotifyRequesterAsync(request, project.Name, ct);
        return Unit.Value;
    }

    private async Task NotifyRequesterAsync(ProjectAccessRequest request, string projectName, CancellationToken ct)
    {
        try
        {
            var target = (await users.GetUsersAsync([request.UserId], ct)).GetValueOrDefault(request.UserId);
            if (target is null) return;
            var approved = request.Status == AccessRequestStatus.Approved;
            var note = string.IsNullOrWhiteSpace(request.DecisionNote) ? "" : $"<p>Note: {System.Net.WebUtility.HtmlEncode(request.DecisionNote)}</p>";
            await email.SendAsync(target.Email, $"Access to {projectName} {(approved ? "approved" : "declined")}",
                $"<p>Your request to join <b>{System.Net.WebUtility.HtmlEncode(projectName)}</b> was {(approved ? "approved" : "declined")}.</p>{note}", ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not notify requester of access request {RequestId}", request.Id);
        }
    }
}
