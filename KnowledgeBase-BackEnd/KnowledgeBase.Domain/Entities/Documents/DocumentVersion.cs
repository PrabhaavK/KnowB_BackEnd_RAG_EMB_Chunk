using KnowledgeBase.Domain.Common;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.Events;
using KnowledgeBase.Domain.Exceptions;

namespace KnowledgeBase.Domain.Entities.Documents;

/// <summary>Immutable source version (kb.DocumentVersions). Only lifecycle state changes.</summary>
public sealed class DocumentVersion : AggregateRoot<long>, IProjectOwned, IHasRowVersion
{
    private DocumentVersion() { }

    public long ProjectId { get; private set; }
    public long DocumentId { get; private set; }
    public Document? Document { get; private set; }
    public int VersionNo { get; private set; }
    public string OriginalFileName { get; private set; } = default!;
    public string StorageKey { get; private set; } = default!;
    public string MimeType { get; private set; } = default!;
    public long ByteLength { get; private set; }
    public byte[] ContentHash { get; private set; } = Array.Empty<byte>();
    public DocumentStatus Status { get; private set; }
    public bool IsPublished { get; private set; }
    public Guid UploadedByUserId { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? ReadyUtc { get; private set; }
    public string? ErrorCode { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    internal static DocumentVersion Create(long projectId, int versionNo, string originalFileName, string storageKey,
        string mimeType, long byteLength, byte[] contentHash, Guid userId, DateTime nowUtc)
    {
        Guard.That(versionNo > 0, "Version number must be positive.");
        Guard.That(byteLength > 0, "File must not be empty.");
        Guard.That(contentHash is { Length: 32 }, "Content hash must be SHA-256.");
        return new DocumentVersion
        {
            ProjectId = projectId,
            VersionNo = versionNo,
            OriginalFileName = Guard.Required(SanitizeFileName(originalFileName), "File name", 255),
            StorageKey = Guard.Required(storageKey, "Storage key", 450),
            MimeType = Guard.Required(mimeType, "MIME type", 100),
            ByteLength = byteLength,
            ContentHash = contentHash,
            Status = DocumentStatus.Pending,
            UploadedByUserId = userId,
            CreatedUtc = nowUtc
        };
    }

    public static string SanitizeFileName(string name)
    {
        var fileName = Path.GetFileName(name ?? string.Empty);
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(fileName.Where(c => !invalid.Contains(c) && !char.IsControl(c)).ToArray()).Trim();
        return cleaned.Length > 255 ? cleaned[^255..] : cleaned;
    }

    public void StartProcessing()
    {
        if (Status is DocumentStatus.Revoked) throw new DomainRuleException("Revoked versions cannot be processed.");
        if (Status is not (DocumentStatus.Pending or DocumentStatus.Failed or DocumentStatus.Ready or DocumentStatus.Processing))
            throw new DomainRuleException($"Cannot process a version in state {Status}.");
        Status = DocumentStatus.Processing;
        ErrorCode = null;
    }

    public void MarkReady(DateTime nowUtc)
    {
        if (Status != DocumentStatus.Processing) throw new DomainRuleException("Only processing versions can become Ready.");
        Status = DocumentStatus.Ready;
        ReadyUtc = nowUtc;
        ErrorCode = null;
        Raise(new DocumentReady(this, nowUtc));
    }

    public void MarkFailed(string errorCode)
    {
        if (Status == DocumentStatus.Revoked) return;
        Status = DocumentStatus.Failed;
        ErrorCode = errorCode.Length > 80 ? errorCode[..80] : errorCode;
        IsPublished = false;
    }

    internal void MarkRevoked()
    {
        Status = DocumentStatus.Revoked;
        IsPublished = false;
    }

    internal void MarkPublished() => IsPublished = true;

    internal void Unpublish() => IsPublished = false;
}
