using KnowledgeBase.Domain.Common;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.Events;
using KnowledgeBase.Domain.Exceptions;

namespace KnowledgeBase.Domain.Entities.Documents;

/// <summary>Logical knowledge document (kb.Documents). Owns immutable versions.</summary>
public sealed class Document : AggregateRoot<long>, IProjectOwned, IHasRowVersion
{
    public static class Categories
    {
        public const string General = "General";
        public const string Architecture = "Architecture";
        public const string Runbook = "Runbook";
        public const string SourceCode = "SourceCode";
        public const string Transcript = "Transcript";
        public const string Generated = "Generated";
    }

    private readonly List<DocumentVersion> _versions = new();

    private Document() { }

    public long ProjectId { get; private set; }
    public string Title { get; private set; } = default!;
    public string Category { get; private set; } = default!;
    public string? Description { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public bool IsRevoked { get; private set; }
    public DateTime? RevokedUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    public IReadOnlyCollection<DocumentVersion> Versions => _versions.AsReadOnly();

    public static Document Create(long projectId, string title, string? category, string? description, Guid userId, DateTime nowUtc)
    {
        Guard.That(projectId > 0, "Project is required.");
        return new Document
        {
            ProjectId = projectId,
            Title = Guard.Required(title, "Title", 250),
            Category = Guard.Optional(category, "Category", 60) ?? Categories.General,
            Description = Guard.Optional(description, "Description", 1000),
            CreatedByUserId = userId,
            CreatedUtc = nowUtc
        };
    }

    public void UpdateMetadata(string title, string? category, string? description)
    {
        EnsureNotRevoked();
        Title = Guard.Required(title, "Title", 250);
        Category = Guard.Optional(category, "Category", 60) ?? Categories.General;
        Description = Guard.Optional(description, "Description", 1000);
    }

    /// <summary>Adds the next immutable version. Caller must have loaded all versions.</summary>
    public DocumentVersion AddVersion(string originalFileName, string storageKey, string mimeType, long byteLength,
        byte[] contentHash, Guid userId, DateTime nowUtc, bool raiseUploaded = true)
    {
        EnsureNotRevoked();
        var next = _versions.Count == 0 ? 1 : _versions.Max(v => v.VersionNo) + 1;
        var version = DocumentVersion.Create(ProjectId, next, originalFileName, storageKey, mimeType, byteLength, contentHash, userId, nowUtc);
        _versions.Add(version);
        if (raiseUploaded) Raise(new DocumentUploaded(this, version, nowUtc));
        return version;
    }

    /// <summary>Switch the published flag atomically to the given Ready version.</summary>
    public void Publish(DocumentVersion version)
    {
        EnsureNotRevoked();
        if (!_versions.Contains(version)) throw new DomainRuleException("Version does not belong to this document.");
        if (version.Status != DocumentStatus.Ready) throw new DomainRuleException("Only Ready versions can be published.");
        foreach (var v in _versions.Where(v => v.IsPublished && v != version)) v.Unpublish();
        version.MarkPublished();
    }

    /// <summary>Immediate SQL revocation; derived vector cleanup is queued through the outbox.</summary>
    public void Revoke(DateTime nowUtc)
    {
        if (IsRevoked) return;
        IsRevoked = true;
        RevokedUtc = nowUtc;
        foreach (var v in _versions) v.MarkRevoked();
        Raise(new DocumentRevoked(this, _versions.Select(v => v.Id).ToList(), nowUtc));
    }

    public void EnsureNotRevoked()
    {
        if (IsRevoked) throw new DomainRuleException("Document has been revoked.");
    }
}
