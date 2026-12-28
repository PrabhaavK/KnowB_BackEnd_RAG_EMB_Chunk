using System.Security.Claims;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Persistence;
using KnowledgeBase.Persistence.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Infrastructure.Identity;

public sealed class UserDirectory(ApplicationDbContext db) : IUserDirectory
{
    private readonly Dictionary<Guid, UserSummary> _cache = new();

    public async Task<IReadOnlyDictionary<Guid, UserSummary>> GetUsersAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        var missing = wanted.Where(id => !_cache.ContainsKey(id)).ToList();
        if (missing.Count > 0)
        {
            var rows = await db.Users.AsNoTracking().Where(u => missing.Contains(u.Id))
                .Select(u => new UserSummary(u.Id, u.Email ?? "", u.DisplayName, u.IsActive)).ToListAsync(ct);
            foreach (var r in rows) _cache[r.Id] = r;
        }
        return wanted.Where(_cache.ContainsKey).ToDictionary(id => id, id => _cache[id]);
    }

    public async Task<UserSummary?> FindByEmailAsync(string email, CancellationToken ct)
    {
        var normalized = email.Trim().ToUpperInvariant();
        return await db.Users.AsNoTracking().Where(u => u.NormalizedEmail == normalized)
            .Select(u => new UserSummary(u.Id, u.Email ?? "", u.DisplayName, u.IsActive)).FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<UserSummary>> SearchAsync(string? term, int take, CancellationToken ct)
    {
        var q = db.Users.AsNoTracking().Where(u => u.IsActive);
        if (!string.IsNullOrWhiteSpace(term))
        {
            var t = term.Trim();
            q = q.Where(u => u.Email!.StartsWith(t) || u.DisplayName.Contains(t));
        }
        return await q.OrderBy(u => u.DisplayName).Take(take)
            .Select(u => new UserSummary(u.Id, u.Email ?? "", u.DisplayName, u.IsActive)).ToListAsync(ct);
    }
}

/// <summary>Admin-only account management. Never exposes password hashes or tokens.</summary>
public sealed class UserAdministration(
    ApplicationDbContext db,
    UserManager<ApplicationUser> users,
    RoleManager<ApplicationRole> roles,
    IEmailSender email,
    IdentityService identity) : IUserAdministration
{
    private sealed class UserRow
    {
        public Guid Id { get; init; }
        public string Email { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public bool IsActive { get; init; }
        public bool EmailConfirmed { get; init; }
        public bool LockedOut { get; init; }
        public bool PendingApproval { get; init; }
        public DateTime CreatedUtc { get; init; }
    }

    private static readonly ListSpec<UserRow> UserSpec = new ListSpec<UserRow>()
        .Column("displayName", x => x.DisplayName).Column("email", x => x.Email).Column("isActive", x => x.IsActive)
        .Column("emailConfirmed", x => x.EmailConfirmed).Column("lockedOut", x => x.LockedOut)
        .Column("pendingApproval", x => x.PendingApproval).Column("createdUtc", x => x.CreatedUtc)
        .Searchable(x => x.DisplayName, x => x.Email)
        .DefaultSort("isActive,-createdUtc");

    public async Task<PagedResult<AdminUserDto>> ListUsersAsync(ListRequest list, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var query = db.Users.AsNoTracking().Select(u => new UserRow
        {
            Id = u.Id, Email = u.Email ?? "", DisplayName = u.DisplayName, IsActive = u.IsActive, EmailConfirmed = u.EmailConfirmed,
            LockedOut = u.LockoutEnd != null && u.LockoutEnd > now, CreatedUtc = u.CreatedUtc,
            PendingApproval = !u.IsActive && u.EmailConfirmed && !db.UserRoles.Any(r => r.UserId == u.Id)
        });
        var page = await UserSpec.ToPageAsync(query, list, ct);
        var ids = page.Items.Select(u => u.Id).ToList();
        var roleRows = await (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id
                              where ids.Contains(ur.UserId) select new { ur.UserId, r.Name }).ToListAsync(ct);
        return page.Map(u => new AdminUserDto(u.Id, u.Email, u.DisplayName, u.IsActive, u.EmailConfirmed, u.LockedOut,
            roleRows.Where(r => r.UserId == u.Id).Select(r => r.Name!).ToList(), u.CreatedUtc));
    }

    public async Task ApproveAsync(Guid userId, CancellationToken ct)
    {
        var user = await Find(userId);
        user.IsActive = true;
        await users.UpdateAsync(user);
        await email.SendAsync(user.Email!, "Your KnowledgeHub AI account is approved",
            $"<p>Hello {System.Net.WebUtility.HtmlEncode(user.DisplayName)},</p><p>An administrator approved your account. You can now sign in.</p>", ct);
    }

    public async Task SetActiveAsync(Guid userId, bool active, CancellationToken ct)
    {
        var user = await Find(userId);
        user.IsActive = active;
        await users.UpdateAsync(user);
        if (!active)
        {
            await users.UpdateSecurityStampAsync(user);
            await identity.RevokeAllAsync(user.Id, ct);
        }
    }

    public async Task SetRolesAsync(Guid userId, IReadOnlyList<string> roleNames, CancellationToken ct)
    {
        var user = await Find(userId);
        var current = await users.GetRolesAsync(user);
        var remove = current.Except(roleNames).ToList();
        var add = roleNames.Except(current).ToList();
        if (remove.Count > 0) await users.RemoveFromRolesAsync(user, remove);
        if (add.Count > 0) await users.AddToRolesAsync(user, add);
        await users.UpdateSecurityStampAsync(user);
    }

    public async Task<IReadOnlyList<RoleDto>> ListRolesAsync(CancellationToken ct)
    {
        var list = await db.Roles.AsNoTracking().OrderBy(r => r.Name).ToListAsync(ct);
        var result = new List<RoleDto>();
        foreach (var r in list)
        {
            var claims = await roles.GetClaimsAsync(r);
            var count = await db.UserRoles.CountAsync(ur => ur.RoleId == r.Id, ct);
            result.Add(new RoleDto(r.Name!, r.Description, claims.Where(c => c.Type == SystemPermissions.ClaimType).Select(c => c.Value).Order().ToList(), count));
        }
        return result;
    }

    public async Task SetRolePermissionsAsync(string roleName, IReadOnlyList<string> permissions, CancellationToken ct)
    {
        var role = await roles.FindByNameAsync(roleName) ?? throw new NotFoundException("Role not found.");
        var existing = (await roles.GetClaimsAsync(role)).Where(c => c.Type == SystemPermissions.ClaimType).ToList();
        foreach (var c in existing.Where(c => !permissions.Contains(c.Value))) await roles.RemoveClaimAsync(role, c);
        foreach (var p in permissions.Where(p => existing.All(c => c.Value != p))) await roles.AddClaimAsync(role, new Claim(SystemPermissions.ClaimType, p));
    }

    private async Task<ApplicationUser> Find(Guid id) =>
        await users.FindByIdAsync(id.ToString()) ?? throw new NotFoundException("User not found.");
}
