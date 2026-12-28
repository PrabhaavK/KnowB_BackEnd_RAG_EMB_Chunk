using KnowledgeBase.Domain.Enums;

namespace KnowledgeBase.Domain.Entities;

public sealed class ChatMessage : BaseEntity
{
    public Guid SessionId { get; set; }

    public ChatRole Role { get; set; }

    public string Content { get; set; } = string.Empty;

    public string? SourceChunkIds { get; set; }

    public short? Feedback { get; set; }

    public ChatSession Session { get; set; } = null!;
}
