using KnowledgeBase.Domain.Enums;

namespace KnowledgeBase.Domain.Entities;

public sealed class Document : BaseEntity
{
    public Guid ProjectId { get; set; }

    public string FileName { get; set; } = string.Empty;

    public string StoredPath { get; set; } = string.Empty;

    public string ContentType { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    public DocumentStatus Status { get; set; } = DocumentStatus.Uploaded;

    public string? ErrorMessage { get; set; }

    public int ChunkCount { get; set; }

    public int UploadedByUserId { get; set; }

    public DateTime? IndexedAt { get; set; }

    public Project Project { get; set; } = null!;

    public User UploadedByUser { get; set; } = null!;

    public ICollection<DocumentChunk> Chunks { get; set; } = [];

    public void MarkProcessing()
    {
        Status = DocumentStatus.Processing;
        ErrorMessage = null;
        UpdatedAt = DateTime.UtcNow;
    }

    public void MarkReady(int chunkCount, DateTime at)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(chunkCount);

        Status = DocumentStatus.Ready;
        ChunkCount = chunkCount;
        ErrorMessage = null;
        IndexedAt = at;
        UpdatedAt = at;
    }

    public void MarkFailed(string error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);

        Status = DocumentStatus.Failed;
        ErrorMessage = error;
        UpdatedAt = DateTime.UtcNow;
    }
}
