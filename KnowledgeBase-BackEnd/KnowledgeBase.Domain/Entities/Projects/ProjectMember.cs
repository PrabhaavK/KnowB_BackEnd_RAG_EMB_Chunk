using KnowledgeBase.Domain.Common;

namespace KnowledgeBase.Domain.Entities.Projects;

/// <summary>User-to-project mapping (core.ProjectMembers). PK(ProjectId, UserId).</summary>
public sealed class ProjectMember : IProjectOwned, IHasRowVersion
{
    private ProjectMember() { }

    public long ProjectId { get; private set; }
    public Guid UserId { get; private set; }
    public string RoleCode { get; private set; } = default!;
    public bool IsActive { get; private set; }
    public DateTime JoinedUtc { get; private set; }
    public DateTime? RevokedUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    internal static ProjectMember Create(Guid userId, string roleCode, DateTime nowUtc) => new()
    {
        UserId = userId,
        RoleCode = roleCode,
        IsActive = true,
        JoinedUtc = nowUtc
    };

    internal void ChangeRole(string roleCode) => RoleCode = roleCode;

    internal void Revoke(DateTime nowUtc)
    {
        IsActive = false;
        RevokedUtc = nowUtc;
    }

    internal void Reactivate(string roleCode, DateTime nowUtc)
    {
        IsActive = true;
        RoleCode = roleCode;
        RevokedUtc = null;
        JoinedUtc = nowUtc;
    }
}

/// <summary>Project role catalog row (core.ProjectRoles).</summary>
public sealed class ProjectRole
{
    private ProjectRole() { }

    public ProjectRole(string code, string name, string description)
    {
        Code = code;
        Name = name;
        Description = description;
    }

    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public string Description { get; private set; } = default!;
}

/// <summary>Per-user display preferences (core.UserPreferences).</summary>
public sealed class UserPreference
{
    private UserPreference() { }

    public Guid UserId { get; private set; }
    public string TimeZone { get; private set; } = "UTC";
    public string Locale { get; private set; } = "en-US";
    public string Theme { get; private set; } = "system";
    public DateTime UpdatedUtc { get; private set; }

    public static UserPreference Default(Guid userId, DateTime nowUtc) => new()
    {
        UserId = userId,
        UpdatedUtc = nowUtc
    };

    public void Update(string timeZone, string locale, string theme, DateTime nowUtc)
    {
        TimeZone = Guard.Required(timeZone, "Time zone", 80);
        Locale = Guard.Required(locale, "Locale", 16);
        var t = Guard.Required(theme, "Theme", 16).ToLowerInvariant();
        Guard.That(t is "light" or "dark" or "system", "Theme must be light, dark or system.");
        Theme = t;
        UpdatedUtc = nowUtc;
    }
}
