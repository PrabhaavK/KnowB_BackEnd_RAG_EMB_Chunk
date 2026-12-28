using KnowledgeBase.Domain.Common;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.Exceptions;

namespace KnowledgeBase.Domain.Entities.Projects;

/// <summary>Project aggregate: lifecycle, owner and membership (core.Projects).</summary>
public sealed class Project : AggregateRoot<long>, IHasRowVersion
{
    private readonly List<ProjectMember> _members = new();

    private Project() { }

    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public string? Description { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public ProjectStatus Status { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    public IReadOnlyCollection<ProjectMember> Members => _members.AsReadOnly();

    public static Project Create(string code, string name, string? description, Guid ownerUserId, DateTime nowUtc)
    {
        var normalizedCode = Guard.Required(code, "Code", 40).ToUpperInvariant();
        Guard.That(normalizedCode.All(c => char.IsLetterOrDigit(c) || c is '-' or '_'),
            "Code may contain only letters, digits, '-' and '_'.");
        Guard.That(ownerUserId != Guid.Empty, "Owner is required.");

        var project = new Project
        {
            Code = normalizedCode,
            Name = Guard.Required(name, "Name", 200),
            Description = Guard.Optional(description, "Description", 2000),
            OwnerUserId = ownerUserId,
            Status = ProjectStatus.Active,
            CreatedUtc = nowUtc,
            UpdatedUtc = nowUtc
        };
        // Owner membership is created with the project (same transaction).
        project._members.Add(ProjectMember.Create(ownerUserId, ProjectRoleCodes.Owner, nowUtc));
        return project;
    }

    public bool IsArchived => Status == ProjectStatus.Archived;

    public void EnsureWritable()
    {
        if (IsArchived) throw new DomainRuleException("Archived projects are read-only.");
    }

    public void Update(string name, string? description, DateTime nowUtc)
    {
        EnsureWritable();
        Name = Guard.Required(name, "Name", 200);
        Description = Guard.Optional(description, "Description", 2000);
        UpdatedUtc = nowUtc;
    }

    public void Archive(DateTime nowUtc)
    {
        Status = ProjectStatus.Archived;
        UpdatedUtc = nowUtc;
    }

    public void Restore(DateTime nowUtc)
    {
        Status = ProjectStatus.Active;
        UpdatedUtc = nowUtc;
    }

    public ProjectMember AddMember(Guid userId, string roleCode, DateTime nowUtc)
    {
        EnsureWritable();
        Guard.That(ProjectRoleCodes.IsValid(roleCode), "Unknown project role.");
        var existing = _members.FirstOrDefault(m => m.UserId == userId);
        if (existing is not null)
        {
            if (existing.IsActive) throw new DomainRuleException("User is already an active member.");
            existing.Reactivate(roleCode, nowUtc);
            UpdatedUtc = nowUtc;
            return existing;
        }

        var member = ProjectMember.Create(userId, roleCode, nowUtc);
        _members.Add(member);
        UpdatedUtc = nowUtc;
        return member;
    }

    public void ChangeMemberRole(Guid userId, string roleCode, DateTime nowUtc)
    {
        EnsureWritable();
        Guard.That(ProjectRoleCodes.IsValid(roleCode), "Unknown project role.");
        var member = ActiveMember(userId);
        if (member.RoleCode == ProjectRoleCodes.Owner && roleCode != ProjectRoleCodes.Owner)
            EnsureAnotherOwner(userId);
        member.ChangeRole(roleCode);
        if (roleCode == ProjectRoleCodes.Owner && OwnerUserId == Guid.Empty) OwnerUserId = userId;
        UpdatedUtc = nowUtc;
    }

    public void RevokeMember(Guid userId, DateTime nowUtc)
    {
        EnsureWritable();
        var member = ActiveMember(userId);
        if (member.RoleCode == ProjectRoleCodes.Owner) EnsureAnotherOwner(userId);
        member.Revoke(nowUtc);
        if (OwnerUserId == userId)
            OwnerUserId = _members.First(m => m.IsActive && m.RoleCode == ProjectRoleCodes.Owner).UserId;
        UpdatedUtc = nowUtc;
    }

    private ProjectMember ActiveMember(Guid userId) =>
        _members.FirstOrDefault(m => m.UserId == userId && m.IsActive)
        ?? throw new DomainRuleException("User is not an active member of this project.");

    private void EnsureAnotherOwner(Guid exceptUserId)
    {
        if (!_members.Any(m => m.IsActive && m.RoleCode == ProjectRoleCodes.Owner && m.UserId != exceptUserId))
            throw new DomainRuleException("A project must keep at least one active owner.");
    }
}
