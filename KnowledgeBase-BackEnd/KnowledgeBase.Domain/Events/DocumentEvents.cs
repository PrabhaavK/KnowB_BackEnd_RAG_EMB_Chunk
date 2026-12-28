using KnowledgeBase.Domain.Common;
using KnowledgeBase.Domain.Entities.Documents;
using KnowledgeBase.Domain.Entities.Workflows;

namespace KnowledgeBase.Domain.Events;

public sealed class DocumentUploaded(Document document, DocumentVersion version, DateTime occurredUtc) : IDomainEvent
{
    public long ProjectId => document.ProjectId;
    public DateTime OccurredUtc { get; } = occurredUtc;
    public object ToPayload() => new { documentId = document.Id, versionId = version.Id, versionNo = version.VersionNo };
}

public sealed class DocumentReady(DocumentVersion version, DateTime occurredUtc) : IDomainEvent
{
    public long ProjectId => version.ProjectId;
    public DateTime OccurredUtc { get; } = occurredUtc;
    public object ToPayload() => new { documentId = version.DocumentId, versionId = version.Id };
}

public sealed class DocumentRevoked(Document document, IReadOnlyList<long> versionIds, DateTime occurredUtc) : IDomainEvent
{
    public long ProjectId => document.ProjectId;
    public DateTime OccurredUtc { get; } = occurredUtc;
    public object ToPayload() => new { documentId = document.Id, versionIds };
}

public sealed class ArtifactReviewed(GeneratedArtifact artifact, DateTime occurredUtc) : IDomainEvent
{
    public long ProjectId => artifact.ProjectId;
    public DateTime OccurredUtc { get; } = occurredUtc;
    public object ToPayload() => new { artifactId = artifact.Id, status = artifact.Status.ToString() };
}
