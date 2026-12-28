using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Application.Features.Administration;

internal static class AdminGuard
{
    public static void Require(ICurrentUser user, string permission)
    {
        if (!user.HasPermission(permission)) throw new ForbiddenException("Administrator permission required.");
    }
}

public sealed record ListUsersQuery(ListRequest List) : IQuery<PagedResult<AdminUserDto>>;

internal sealed class ListUsersHandler(IUserAdministration admin, ICurrentUser user) : IQueryHandler<ListUsersQuery, PagedResult<AdminUserDto>>
{
    public Task<PagedResult<AdminUserDto>> Handle(ListUsersQuery q, CancellationToken ct)
    {
        AdminGuard.Require(user, SystemPermissions.UsersManage);
        return admin.ListUsersAsync(q.List, ct);
    }
}

public sealed record ApproveUserCommand(Guid UserId) : ICommand<Unit>;

internal sealed class ApproveUserHandler(IUserAdministration admin, ICurrentUser user) : ICommandHandler<ApproveUserCommand, Unit>
{
    public async Task<Unit> Handle(ApproveUserCommand c, CancellationToken ct)
    {
        AdminGuard.Require(user, SystemPermissions.UsersManage);
        await admin.ApproveAsync(c.UserId, ct);
        return Unit.Value;
    }
}

public sealed record SetUserActiveCommand(Guid UserId, bool Active) : ICommand<Unit>;

internal sealed class SetUserActiveHandler(IUserAdministration admin, ICurrentUser user) : ICommandHandler<SetUserActiveCommand, Unit>
{
    public async Task<Unit> Handle(SetUserActiveCommand c, CancellationToken ct)
    {
        AdminGuard.Require(user, SystemPermissions.UsersManage);
        if (c.UserId == user.UserId && !c.Active) throw new ConflictException("You cannot deactivate your own account.");
        await admin.SetActiveAsync(c.UserId, c.Active, ct);
        return Unit.Value;
    }
}

public sealed record SetUserRolesCommand(Guid UserId, IReadOnlyList<string> Roles) : ICommand<Unit>;

internal sealed class SetUserRolesHandler(IUserAdministration admin, ICurrentUser user) : ICommandHandler<SetUserRolesCommand, Unit>
{
    public async Task<Unit> Handle(SetUserRolesCommand c, CancellationToken ct)
    {
        AdminGuard.Require(user, SystemPermissions.UsersManage);
        var unknown = c.Roles.Except(SystemRoles.All).ToList();
        if (unknown.Count > 0) throw ValidationException.For("roles", $"Unknown roles: {string.Join(", ", unknown)}");
        if (c.UserId == user.UserId && !c.Roles.Contains(SystemRoles.Admin) && user.IsInRole(SystemRoles.Admin))
            throw new ConflictException("You cannot remove your own Admin role.");
        await admin.SetRolesAsync(c.UserId, c.Roles, ct);
        return Unit.Value;
    }
}

public sealed record ListRolesQuery : IQuery<IReadOnlyList<RoleDto>>;

internal sealed class ListRolesHandler(IUserAdministration admin, ICurrentUser user) : IQueryHandler<ListRolesQuery, IReadOnlyList<RoleDto>>
{
    public Task<IReadOnlyList<RoleDto>> Handle(ListRolesQuery q, CancellationToken ct)
    {
        if (!user.HasPermission(SystemPermissions.RolesManage) && !user.HasPermission(SystemPermissions.UsersManage))
            throw new ForbiddenException("Administrator permission required.");
        return admin.ListRolesAsync(ct);
    }
}

public sealed record SetRolePermissionsCommand(string RoleName, IReadOnlyList<string> Permissions) : ICommand<Unit>;

internal sealed class SetRolePermissionsHandler(IUserAdministration admin, ICurrentUser user) : ICommandHandler<SetRolePermissionsCommand, Unit>
{
    public async Task<Unit> Handle(SetRolePermissionsCommand c, CancellationToken ct)
    {
        AdminGuard.Require(user, SystemPermissions.RolesManage);
        var unknown = c.Permissions.Except(SystemPermissions.All).ToList();
        if (unknown.Count > 0) throw ValidationException.For("permissions", $"Unknown permissions: {string.Join(", ", unknown)}");
        if (c.RoleName == SystemRoles.Admin && (!c.Permissions.Contains(SystemPermissions.RolesManage) || !c.Permissions.Contains(SystemPermissions.UsersManage)))
            throw new ConflictException("The Admin role must keep users.manage and roles.manage.");
        await admin.SetRolePermissionsAsync(c.RoleName, c.Permissions, ct);
        return Unit.Value;
    }
}

// ───────────── Audit logs ─────────────

public sealed record AuditLogDto(long Id, long? ProjectId, string? ProjectName, Guid? ActorUserId, string? ActorName, string Action,
    string EntityType, string EntityKey, string Outcome, Guid CorrelationId, DateTime OccurredUtc, string? DetailJson);

public sealed record ListAuditLogsQuery(ListRequest List) : IQuery<PagedResult<AuditLogDto>>;

internal sealed class AuditRow
{
    public long Id { get; init; }
    public long? ProjectId { get; init; }
    public string? ProjectName { get; init; }
    public Guid? ActorUserId { get; init; }
    public string Action { get; init; } = "";
    public string EntityType { get; init; } = "";
    public string EntityKey { get; init; } = "";
    public AuditOutcome Outcome { get; init; }
    public Guid CorrelationId { get; init; }
    public DateTime OccurredUtc { get; init; }
    public string? DetailJson { get; init; }
}

internal sealed class ListAuditLogsHandler(IApplicationDbContext db, ICurrentUser user, IUserDirectory users)
    : IQueryHandler<ListAuditLogsQuery, PagedResult<AuditLogDto>>
{
    internal static readonly ListSpec<AuditRow> Spec = new ListSpec<AuditRow>()
        .Column("id", x => x.Id).Column("occurredUtc", x => x.OccurredUtc).Column("action", x => x.Action)
        .Column("entityType", x => x.EntityType).Column("entityKey", x => x.EntityKey).Column("outcome", x => x.Outcome)
        .Column("projectId", x => x.ProjectId).Column("projectName", x => x.ProjectName)
        .Column("actorUserId", x => x.ActorUserId, sortable: false).Column("correlationId", x => x.CorrelationId, sortable: false)
        .Searchable(x => x.Action, x => x.EntityType, x => x.EntityKey, x => x.ProjectName)
        .DefaultSort("-occurredUtc,-id");

    public async Task<PagedResult<AuditLogDto>> Handle(ListAuditLogsQuery q, CancellationToken ct)
    {
        AdminGuard.Require(user, SystemPermissions.AuditRead);
        var query = db.AuditLogs.AsNoTracking().Select(a => new AuditRow
        {
            Id = a.Id, ProjectId = a.ProjectId, ActorUserId = a.ActorUserId, Action = a.Action, EntityType = a.EntityType,
            EntityKey = a.EntityKey, Outcome = a.Outcome, CorrelationId = a.CorrelationId, OccurredUtc = a.OccurredUtc, DetailJson = a.DetailJson,
            ProjectName = db.Projects.Where(p => p.Id == a.ProjectId).Select(p => p.Name).FirstOrDefault()
        });
        var page = await Spec.ToPageAsync(query, q.List with { PageSize = Math.Min(q.List.PageSize, 500) }, ct);
        var names = await users.GetUsersAsync(page.Items.Where(r => r.ActorUserId != null).Select(r => r.ActorUserId!.Value), ct);
        return page.Map(r => new AuditLogDto(r.Id, r.ProjectId, r.ProjectName, r.ActorUserId,
            r.ActorUserId is { } id ? names.GetValueOrDefault(id)?.DisplayName ?? "Unknown" : "System",
            r.Action, r.EntityType, r.EntityKey, r.Outcome.ToString(), r.CorrelationId, r.OccurredUtc, r.DetailJson));
    }
}
