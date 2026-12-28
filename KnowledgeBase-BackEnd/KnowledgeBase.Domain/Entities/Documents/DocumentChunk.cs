using KnowledgeBase.Domain.Common;
using KnowledgeBase.Domain.Enums;

namespace KnowledgeBase.Domain.Entities.Documents;

/// <summary>Evidence with source provenance (kb.DocumentChunks). Immutable once indexed.</summary>
public sealed class DocumentChunk : Entity<long>, IProjectOwned
{
    private DocumentChunk() { }

    public long ProjectId { get; private set; }
    public long DocumentVersionId { get; private set; }
    public DocumentVersion? DocumentVersion { get; private set; }
    public int Ordinal { get; private set; }
    public int TokenCount { get; private set; }
    public string Content { get; private set; } = default!;
    public byte[] ContentHash { get; private set; } = Array.Empty<byte>();
    public string SourceLocatorJson { get; private set; } = "{}";
    public DateTime CreatedUtc { get; private set; }

    public static DocumentChunk Create(long projectId, long versionId, int ordinal, int tokenCount, string content,
        byte[] contentHash, string sourceLocatorJson, DateTime nowUtc)
    {
        Guard.That(ordinal >= 0, "Chunk ordinal must be zero or positive.");
        Guard.That(!string.IsNullOrWhiteSpace(content), "Chunk content is required.");
        return new DocumentChunk
        {
            ProjectId = projectId,
            DocumentVersionId = versionId,
            Ordinal = ordinal,
            TokenCount = Math.Max(1, tokenCount),
            Content = content,
            ContentHash = contentHash,
            SourceLocatorJson = string.IsNullOrWhiteSpace(sourceLocatorJson) ? "{}" : sourceLocatorJson,
            CreatedUtc = nowUtc
        };
    }
}

/// <summary>Embedding model + chunker configuration (kb.EmbeddingProfiles). Never changed in place.</summary>
public sealed class EmbeddingProfile : Entity<long>
{
    private EmbeddingProfile() { }

    public string ModelName { get; private set; } = default!;
    public string ModelRevision { get; private set; } = default!;
    public int Dimensions { get; private set; }
    public string CollectionName { get; private set; } = default!;
    public string ChunkerVersion { get; private set; } = default!;
    public bool IsActive { get; private set; }

    public static EmbeddingProfile Create(string modelName, string modelRevision, int dimensions, string chunkerVersion)
    {
        Guard.That(dimensions > 0, "Dimensions must be positive.");
        var model = Guard.Required(modelName, "Model name", 150);
        var revision = Guard.Required(modelRevision, "Model revision", 100);
        var chunker = Guard.Required(chunkerVersion, "Chunker version", 40);
        var collection = $"kb_{Slug(model)}_{dimensions}_{Slug(chunker)}";
        return new EmbeddingProfile
        {
            ModelName = model,
            ModelRevision = revision,
            Dimensions = dimensions,
            ChunkerVersion = chunker,
            CollectionName = collection.Length > 120 ? collection[..120] : collection,
            IsActive = false
        };
    }

    private static string Slug(string s) => new(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

    public void Activate() => IsActive = true;
    public void Deactivate() => IsActive = false;
}

/// <summary>Chunk → vector mapping (kb.ChunkEmbeddings). Vector bytes are derived data and rebuildable.</summary>
public sealed class ChunkEmbedding : IProjectOwned
{
    private ChunkEmbedding() { }

    public long ProjectId { get; private set; }
    public long ChunkId { get; private set; }
    public long ProfileId { get; private set; }
    public Guid PointId { get; private set; }
    public EmbeddingStatus Status { get; private set; }
    public DateTime? IndexedUtc { get; private set; }
    public string? ErrorCode { get; private set; }
    public byte[]? Vector { get; private set; }

    public static ChunkEmbedding Indexed(long projectId, long chunkId, long profileId, Guid pointId, byte[] vector, DateTime nowUtc) => new()
    {
        ProjectId = projectId,
        ChunkId = chunkId,
        ProfileId = profileId,
        PointId = pointId,
        Status = EmbeddingStatus.Indexed,
        IndexedUtc = nowUtc,
        Vector = vector
    };

    public void Reindex(byte[] vector, DateTime nowUtc)
    {
        Vector = vector;
        Status = EmbeddingStatus.Indexed;
        IndexedUtc = nowUtc;
        ErrorCode = null;
    }

    public void MarkDeleted()
    {
        Status = EmbeddingStatus.Deleted;
        Vector = null;
    }
}
