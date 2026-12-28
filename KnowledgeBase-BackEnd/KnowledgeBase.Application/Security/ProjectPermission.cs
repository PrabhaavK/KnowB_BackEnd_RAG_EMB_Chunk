using KnowledgeBase.Domain.Enums;

namespace KnowledgeBase.Application.Security;

/// <summary>Project-scoped operations. Mapped to fixed project roles by <see cref="ProjectPermissionPolicy"/>.</summary>
public enum ProjectPermission
{
    View,
    Chat,
    UploadDocuments,
    ManageDocuments,
    ManageKt,
    GenerateContent,
    ReviewContent,
    ManageAssessments,
    TakeAssessments,
    ManageOnboarding,
    ManageGaps,
    ViewReports,
    ManageMembers,
    ManageProject
}

public static class ProjectPermissionPolicy
{
    private static readonly ProjectPermission[] ReadOnlyOperations =
        [ProjectPermission.View, ProjectPermission.Chat, ProjectPermission.TakeAssessments, ProjectPermission.ViewReports];

    private static readonly Dictionary<string, HashSet<ProjectPermission>> Grants = new()
    {
        [ProjectRoleCodes.Viewer] = [ProjectPermission.View, ProjectPermission.Chat],
        [ProjectRoleCodes.Learner] = [ProjectPermission.View, ProjectPermission.Chat, ProjectPermission.TakeAssessments],
        [ProjectRoleCodes.Contributor] =
        [
            ProjectPermission.View, ProjectPermission.Chat, ProjectPermission.TakeAssessments,
            ProjectPermission.UploadDocuments, ProjectPermission.ManageKt, ProjectPermission.GenerateContent,
            ProjectPermission.ManageAssessments, ProjectPermission.ManageGaps
        ],
        [ProjectRoleCodes.Manager] =
        [
            ProjectPermission.View, ProjectPermission.Chat, ProjectPermission.TakeAssessments,
            ProjectPermission.UploadDocuments, ProjectPermission.ManageDocuments, ProjectPermission.ManageKt,
            ProjectPermission.GenerateContent, ProjectPermission.ReviewContent, ProjectPermission.ManageAssessments,
            ProjectPermission.ManageOnboarding, ProjectPermission.ManageGaps, ProjectPermission.ViewReports,
            ProjectPermission.ManageMembers
        ],
        [ProjectRoleCodes.Owner] = Enum.GetValues<ProjectPermission>().ToHashSet()
    };

    /// <summary>Archived projects are read-only: only read operations and project management remain.</summary>
    public static bool Allows(string roleCode, ProjectPermission permission, bool projectArchived)
    {
        if (!Grants.TryGetValue(roleCode, out var set) || !set.Contains(permission)) return false;
        if (!projectArchived) return true;
        return ReadOnlyOperations.Contains(permission) || permission == ProjectPermission.ManageProject;
    }

    public static IReadOnlyList<string> PermissionsFor(string roleCode, bool archived) =>
        Enum.GetValues<ProjectPermission>().Where(p => Allows(roleCode, p, archived)).Select(p => p.ToString()).ToList();
}
