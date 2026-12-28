using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Security;
using KnowledgeBase.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Infrastructure.Authorization;

/// <summary>
/// SQL is the authorization authority. Non-members get 404 (no existence leak); members lacking the role get 403.
/// Global Admin does not automatically read project content.
/// </summary>
public sealed class ProjectAccessService(IApplicationDbContext db, ICurrentUser user) : IProjectAccess
{
    private readonly Dictionary<(long, Guid), ProjectAccessInfo?> _cache = new();

    public async Task<ProjectAccessInfo> EnsureAsync(long projectId, ProjectPermission permission, CancellationToken ct)
    {
        if (!user.IsAuthenticated) throw new ForbiddenException("Authentication required.");
        var info = await TryGetAsync(projectId, user.UserId, ct) ?? throw new NotFoundException("Project not found.");
        if (!info.Has(permission))
            throw new ForbiddenException(info.ProjectArchived && permission is not (ProjectPermission.View or ProjectPermission.Chat)
                ? "This project is archived and read-only."
                : "Your project role does not allow this action.");
        return info;
    }

    public async Task<ProjectAccessInfo?> TryGetAsync(long projectId, Guid userId, CancellationToken ct)
    {
        if (_cache.TryGetValue((projectId, userId), out var cached)) return cached;
        var row = await (from m in db.ProjectMembers.AsNoTracking()
                         join p in db.Projects.AsNoTracking() on m.ProjectId equals p.Id
                         where m.ProjectId == projectId && m.UserId == userId && m.IsActive
                         select new { m.RoleCode, p.Status }).FirstOrDefaultAsync(ct);
        var info = row is null ? null : new ProjectAccessInfo(projectId, userId, row.RoleCode, row.Status == ProjectStatus.Archived);
        _cache[(projectId, userId)] = info;
        return info;
    }

    public async Task<IReadOnlyList<long>> GetAccessibleProjectIdsAsync(CancellationToken ct)
    {
        if (!user.IsAuthenticated) return [];
        var uid = user.UserId;
        return await db.ProjectMembers.AsNoTracking().Where(m => m.UserId == uid && m.IsActive).Select(m => m.ProjectId).ToListAsync(ct);
    }
}

/// <summary>Identity for background work (no HTTP principal). Jobs re-check the requester explicitly.</summary>
public sealed class SystemCurrentUser : ICurrentUser
{
    public bool IsAuthenticated => false;
    public Guid UserId => Guid.Empty;
    public string? Email => null;
    public string? DisplayName => "System";
    public bool IsInRole(string role) => false;
    public bool HasPermission(string permission) => false;
}
