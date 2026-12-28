namespace KnowledgeBase.Domain.Entities;

public sealed class DocumentChunk : BaseEntity
{
    public Guid DocumentId { get; set; }

    public Guid ProjectId { get; set; }

    public int ChunkIndex { get; set; }

    public int? PageFrom { get; set; }

    public int? PageTo { get; set; }

    public string Content { get; set; } = string.Empty;

    public int TokenCount { get; set; }

    public float[] Embedding { get; set; } = [];

    public Document Document { get; set; } = null!;

    public Project Project { get; set; } = null!;
}
