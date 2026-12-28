using KnowledgeBase.Application.Security;

namespace KnowledgeBase.Application.Abstractions.Security;

/// <summary>Trusted principal identity (resolved from the validated JWT, never from request bodies).</summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    Guid UserId { get; }
    string? Email { get; }
    string? DisplayName { get; }
    bool IsInRole(string role);
    bool HasPermission(string permission);
}

/// <summary>Project-level authorization against SQL membership. Rechecked on every operation.</summary>
public interface IProjectAccess
{
    /// <summary>Throws ForbiddenException / NotFoundException when the current user lacks the permission.</summary>
    Task<ProjectAccessInfo> EnsureAsync(long projectId, ProjectPermission permission, CancellationToken ct);

    Task<ProjectAccessInfo?> TryGetAsync(long projectId, Guid userId, CancellationToken ct);

    /// <summary>Active project ids for the current user.</summary>
    Task<IReadOnlyList<long>> GetAccessibleProjectIdsAsync(CancellationToken ct);
}

public sealed record ProjectAccessInfo(long ProjectId, Guid UserId, string RoleCode, bool ProjectArchived)
{
    public bool Has(ProjectPermission permission) => ProjectPermissionPolicy.Allows(RoleCode, permission, ProjectArchived);
}

/// <summary>Credential operations are delegated to ASP.NET Core Identity in Infrastructure.</summary>
public interface IIdentityService
{
    Task<RegisterResult> RegisterAsync(string email, string displayName, string password, CancellationToken ct);
    Task ConfirmEmailAsync(Guid userId, string token, CancellationToken ct);
    Task ResendConfirmationAsync(string email, CancellationToken ct);
    Task<AuthResult> LoginAsync(string email, string password, CancellationToken ct);
    Task<AuthResult> RefreshAsync(string refreshToken, CancellationToken ct);
    Task LogoutAsync(string? refreshToken, CancellationToken ct);
    Task ForgotPasswordAsync(string email, CancellationToken ct);
    Task ResetPasswordAsync(string email, string token, string newPassword, CancellationToken ct);
    /// <summary>Changes the password, rotates the security stamp and signs out every other session.</summary>
    Task ChangePasswordAsync(Guid userId, string currentPassword, string newPassword, string? currentRefreshToken, CancellationToken ct);
    Task<IReadOnlyList<SessionDto>> ListSessionsAsync(Guid userId, string? currentRefreshToken, CancellationToken ct);
    /// <summary>Signs out every session except the current one. Returns the number of sessions revoked.</summary>
    Task<int> RevokeOtherSessionsAsync(Guid userId, string? currentRefreshToken, CancellationToken ct);
    Task<UserProfileDto> GetProfileAsync(Guid userId, CancellationToken ct);
    Task UpdateProfileAsync(Guid userId, string displayName, CancellationToken ct);
}

/// <summary>A signed-in device/browser (one refresh-token family).</summary>
public sealed record SessionDto(Guid Id, DateTime SignedInUtc, DateTime LastActiveUtc, DateTime ExpiresUtc, bool IsCurrent);

public sealed record RegisterResult(Guid UserId, bool RequiresEmailConfirmation, bool RequiresApproval);

public sealed record AuthResult(string AccessToken, DateTime AccessTokenExpiresUtc, string RefreshToken, DateTime RefreshTokenExpiresUtc, UserProfileDto User);

public sealed record UserProfileDto(Guid Id, string Email, string DisplayName, IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions, bool IsActive, bool EmailConfirmed, DateTime CreatedUtc);

/// <summary>Read-only user lookup for display names and membership invitations.</summary>
public interface IUserDirectory
{
    Task<IReadOnlyDictionary<Guid, UserSummary>> GetUsersAsync(IEnumerable<Guid> ids, CancellationToken ct);
    Task<UserSummary?> FindByEmailAsync(string email, CancellationToken ct);
    Task<IReadOnlyList<UserSummary>> SearchAsync(string? term, int take, CancellationToken ct);
}

public sealed record UserSummary(Guid Id, string Email, string DisplayName, bool IsActive);

/// <summary>Admin-only account and role management.</summary>
public interface IUserAdministration
{
    Task<Common.PagedResult<AdminUserDto>> ListUsersAsync(Common.ListRequest list, CancellationToken ct);
    Task ApproveAsync(Guid userId, CancellationToken ct);
    Task SetActiveAsync(Guid userId, bool active, CancellationToken ct);
    Task SetRolesAsync(Guid userId, IReadOnlyList<string> roles, CancellationToken ct);
    Task<IReadOnlyList<RoleDto>> ListRolesAsync(CancellationToken ct);
    Task SetRolePermissionsAsync(string roleName, IReadOnlyList<string> permissions, CancellationToken ct);
}

public sealed record AdminUserDto(Guid Id, string Email, string DisplayName, bool IsActive, bool EmailConfirmed,
    bool LockedOut, IReadOnlyList<string> Roles, DateTime CreatedUtc);

public sealed record RoleDto(string Name, string? Description, IReadOnlyList<string> Permissions, int UserCount);
