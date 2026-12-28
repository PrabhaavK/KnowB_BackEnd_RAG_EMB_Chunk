namespace KnowledgeBase.Domain.Enums;

/// <summary>Fixed project role catalog (core.ProjectRoles). Codes are stable identifiers.</summary>
public static class ProjectRoleCodes
{
    public const string Owner = "Owner";
    public const string Manager = "Manager";
    public const string Contributor = "Contributor";
    public const string Learner = "Learner";
    public const string Viewer = "Viewer";

    public static readonly IReadOnlyList<string> All = [Owner, Manager, Contributor, Learner, Viewer];

    public static bool IsValid(string? code) => code is not null && All.Contains(code);

    /// <summary>Higher rank = broader access.</summary>
    public static int Rank(string code) => code switch
    {
        Owner => 50,
        Manager => 40,
        Contributor => 30,
        Learner => 20,
        Viewer => 10,
        _ => 0
    };
}

/// <summary>Global (system) roles stored in auth.Roles.</summary>
public static class SystemRoles
{
    public const string Admin = "Admin";
    public const string Auditor = "Auditor";
    public const string Operator = "Operator";
    public const string User = "User";

    public static readonly IReadOnlyList<string> All = [Admin, Auditor, Operator, User];
}

/// <summary>Global permission claims ("perm") carried in auth.RoleClaims and the JWT.</summary>
public static class SystemPermissions
{
    public const string ClaimType = "perm";
    public const string UsersManage = "users.manage";
    public const string RolesManage = "roles.manage";
    public const string AuditRead = "audit.read";
    public const string JobsOperate = "jobs.operate";
    public const string ProjectsCreate = "projects.create";

    public static readonly IReadOnlyList<string> All = [UsersManage, RolesManage, AuditRead, JobsOperate, ProjectsCreate];
}
