using Microsoft.AspNetCore.Identity;

namespace KnowledgeBase.Persistence.Identity;

/// <summary>auth.Users. Credentials stay in Identity; domain references users by Guid only.</summary>
public sealed class ApplicationUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>False until an administrator approves the account (and after deactivation).</summary>
    public bool IsActive { get; set; }

    public DateTime CreatedUtc { get; set; }
}

/// <summary>auth.Roles (global roles: Admin, Auditor, Operator, User).</summary>
public sealed class ApplicationRole : IdentityRole<Guid>
{
    public ApplicationRole() { }

    public ApplicationRole(string name, string? description) : base(name)
    {
        Description = description;
    }

    public string? Description { get; set; }
}

/// <summary>auth.RefreshTokens — only SHA-256 hashes are stored; rotation within a family, reuse revokes the family.</summary>
public sealed class RefreshToken
{
    public long Id { get; set; }
    public Guid UserId { get; set; }
    public byte[] TokenHash { get; set; } = Array.Empty<byte>();
    public Guid FamilyId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? RevokedUtc { get; set; }
    public long? ReplacedById { get; set; }
}
