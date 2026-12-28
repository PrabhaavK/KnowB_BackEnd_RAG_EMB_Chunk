using KnowledgeBase.Domain.Common;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.Exceptions;

namespace KnowledgeBase.Domain.Entities.Chat;

/// <summary>Private project chat (chat.Conversations).</summary>
public sealed class Conversation : AggregateRoot<long>, IProjectOwned, IHasRowVersion
{
    private Conversation() { }

    public long ProjectId { get; private set; }
    public Guid OwnerUserId { get; private set; }
    public string Title { get; private set; } = default!;
    public bool IsArchived { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    public static Conversation Start(long projectId, Guid ownerUserId, string? title, DateTime nowUtc) => new()
    {
        ProjectId = projectId,
        OwnerUserId = ownerUserId,
        Title = Guard.Optional(title, "Title", 200) ?? "New conversation",
        CreatedUtc = nowUtc,
        UpdatedUtc = nowUtc
    };

    public void EnsureOwner(Guid userId)
    {
        if (OwnerUserId != userId) throw new DomainRuleException("Conversation belongs to another user.");
    }

    public void Rename(string title, DateTime nowUtc)
    {
        Title = Guard.Required(title, "Title", 200);
        UpdatedUtc = nowUtc;
    }

    public void Archive(DateTime nowUtc)
    {
        IsArchived = true;
        UpdatedUtc = nowUtc;
    }

    /// <summary>Bumps UpdatedUtc (and the rowversion) so concurrent sends conflict instead of racing sequence numbers.</summary>
    public void Touch(DateTime nowUtc)
    {
        if (IsArchived) throw new DomainRuleException("Archived conversations are read-only.");
        UpdatedUtc = nowUtc;
    }

    public void AutoTitle(string question)
    {
        if (Title != "New conversation") return;
        var t = question.Trim().ReplaceLineEndings(" ");
        Title = t.Length > 60 ? t[..57] + "..." : t;
    }
}

/// <summary>Prompt / response history (chat.Messages).</summary>
public sealed class Message : Entity<long>, IProjectOwned
{
    private readonly List<MessageCitation> _citations = new();

    private Message() { }

    public long ProjectId { get; private set; }
    public long ConversationId { get; private set; }
    public int SequenceNo { get; private set; }
    public MessageRole Role { get; private set; }
    public MessageStatus Status { get; private set; }
    public string Content { get; private set; } = string.Empty;
    public string? ModelName { get; private set; }
    public Guid RequestId { get; private set; }
    public DateTime CreatedUtc { get; private set; }

    public IReadOnlyCollection<MessageCitation> Citations => _citations.AsReadOnly();

    public static Message User(long projectId, long conversationId, int sequenceNo, string content, Guid requestId, DateTime nowUtc)
    {
        Guard.That(sequenceNo > 0, "Sequence must be positive.");
        return new Message
        {
            ProjectId = projectId,
            ConversationId = conversationId,
            SequenceNo = sequenceNo,
            Role = MessageRole.User,
            Status = MessageStatus.Completed,
            Content = Guard.Required(content, "Question", 8000),
            RequestId = requestId,
            CreatedUtc = nowUtc
        };
    }

    public static Message PendingAssistant(long projectId, long conversationId, int sequenceNo, Guid requestId, string modelName, DateTime nowUtc) => new()
    {
        ProjectId = projectId,
        ConversationId = conversationId,
        SequenceNo = sequenceNo,
        Role = MessageRole.Assistant,
        Status = MessageStatus.Pending,
        Content = string.Empty,
        ModelName = modelName,
        RequestId = requestId,
        CreatedUtc = nowUtc
    };

    /// <summary>Finalize answer and citations together (one transaction).</summary>
    public void Complete(string content, IEnumerable<(long ChunkId, decimal? Score)> citations, DateTime nowUtc)
    {
        if (Role != MessageRole.Assistant) throw new DomainRuleException("Only assistant messages can be completed.");
        if (Status != MessageStatus.Pending) throw new DomainRuleException("Message already finalized.");
        Content = content;
        Status = MessageStatus.Completed;
        var ordinal = 1;
        foreach (var (chunkId, score) in citations)
            _citations.Add(MessageCitation.Create(ProjectId, chunkId, ordinal++, score, nowUtc));
    }

    public void Fail(string safeMessage)
    {
        if (Status != MessageStatus.Pending) return;
        Status = MessageStatus.Failed;
        Content = safeMessage;
    }

    public void Cancel(string partialContent)
    {
        if (Status != MessageStatus.Pending) return;
        Status = MessageStatus.Cancelled;
        Content = partialContent;
    }
}

/// <summary>Answer evidence (chat.MessageCitations).</summary>
public sealed class MessageCitation : Entity<long>, IProjectOwned
{
    private MessageCitation() { }

    public long ProjectId { get; private set; }
    public long MessageId { get; private set; }
    public long ChunkId { get; private set; }
    public int Ordinal { get; private set; }
    public decimal? RelevanceScore { get; private set; }
    public DateTime CreatedUtc { get; private set; }

    internal static MessageCitation Create(long projectId, long chunkId, int ordinal, decimal? score, DateTime nowUtc) => new()
    {
        ProjectId = projectId,
        ChunkId = chunkId,
        Ordinal = ordinal,
        RelevanceScore = score is null ? null : Math.Round(score.Value, 6),
        CreatedUtc = nowUtc
    };
}
