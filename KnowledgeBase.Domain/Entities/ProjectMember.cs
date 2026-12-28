namespace KnowledgeBase.Domain.Entities;

public sealed class ProjectMember
{
    public Guid ProjectId { get; set; }

    public int UserId { get; set; }

    public DateTime AddedAt { get; set; }

    public Project Project { get; set; } = null!;

    public User User { get; set; } = null!;
}
