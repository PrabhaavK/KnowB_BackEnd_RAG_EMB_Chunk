namespace KnowledgeBase.Domain.Entities;

public sealed class ChatSession : BaseEntity
{
    public int UserId { get; set; }

    public Guid ProjectId { get; set; }

    public string Title { get; set; } = string.Empty;

    public User User { get; set; } = null!;

    public Project Project { get; set; } = null!;

    public ICollection<ChatMessage> Messages { get; set; } = [];
}
