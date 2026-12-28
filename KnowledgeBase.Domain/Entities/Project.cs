namespace KnowledgeBase.Domain.Entities;

public sealed class Project : BaseEntity
{
    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    public bool IsArchived { get; set; }

    public int CreatedByUserId { get; set; }

    public User CreatedByUser { get; set; } = null!;

    public ICollection<ProjectMember> Members { get; set; } = [];

    public ICollection<Document> Documents { get; set; } = [];

    public ICollection<ChatSession> ChatSessions { get; set; } = [];
}
