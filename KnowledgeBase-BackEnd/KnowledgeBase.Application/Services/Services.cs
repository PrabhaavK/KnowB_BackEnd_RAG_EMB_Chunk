using System.Text;
using KnowledgeBase.Application.Abstractions.Documents;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Domain.Entities.Documents;
using KnowledgeBase.Domain.Entities.Operations;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Application.Services;

/// <summary>Creates durable jobs with project-unique idempotency keys. Caller commits.</summary>
public sealed class JobScheduler(IApplicationDbContext db, IOptions<JobOptions> options)
{
    private readonly JobOptions _options = options.Value;

    public async Task<Job> EnqueueDocumentJobAsync(long projectId, Guid userId, JobKind kind, long versionId, DateTime nowUtc, CancellationToken ct)
    {
        var key = kind switch
        {
            JobKind.Ingest => $"ingest:v{versionId}",
            JobKind.Cleanup => $"cleanup:v{versionId}",
            _ => $"{kind.ToString().ToLowerInvariant()}:v{versionId}:{nowUtc:yyyyMMddHHmmssfff}"
        };

        // Idempotent: reuse an active job for the same work item.
        var active = await db.Jobs.FirstOrDefaultAsync(j => j.ProjectId == projectId && j.DocumentVersionId == versionId
            && j.Kind == kind && (j.Status == JobStatus.Pending || j.Status == JobStatus.Running || j.Status == JobStatus.RetryScheduled), ct);
        if (active is not null) return active;

        var existing = await db.Jobs.FirstOrDefaultAsync(j => j.ProjectId == projectId && j.IdempotencyKey == key, ct);
        if (existing is not null)
        {
            if (existing.Status is JobStatus.Failed or JobStatus.Cancelled) existing.Retry(nowUtc);
            return existing;
        }

        var job = Job.ForDocument(projectId, userId, kind, versionId, key, _options.MaxAttempts, nowUtc);
        db.Jobs.Add(job);
        return job;
    }

    public Job EnqueueWorkflowJob(long projectId, Guid userId, long runId, DateTime nowUtc)
    {
        var job = Job.ForWorkflow(projectId, userId, runId, $"wf:{runId}", _options.MaxAttempts, nowUtc);
        db.Jobs.Add(job);
        return job;
    }
}

/// <summary>Stores generated or pasted text (transcripts, artifacts) as a private document version.</summary>
public sealed class TextDocumentWriter(IApplicationDbContext db, IFileStore files)
{
    public async Task<(Document Document, DocumentVersion Version)> CreateAsync(long projectId, string title, string category,
        string fileName, string text, Guid userId, DateTime nowUtc, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        StoredFile stored;
        await using (var ms = new MemoryStream(bytes))
            stored = await files.SaveAsync(ms, 50 * 1024 * 1024, ct);

        var document = Document.Create(projectId, title, category, null, userId, nowUtc);
        var version = document.AddVersion(fileName, stored.StorageKey, fileName.EndsWith(".md") ? "text/markdown" : "text/plain",
            stored.ByteLength, stored.Sha256, userId, nowUtc, raiseUploaded: false);
        db.Documents.Add(document);
        return (document, version);
    }

    public async Task<string> ReadTextAsync(string storageKey, CancellationToken ct)
    {
        await using var stream = await files.OpenReadAsync(storageKey, ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync(ct);
    }
}

/// <summary>Resolves chunk ids into client citations, suppressing sources that are no longer authorized.</summary>
public sealed class CitationBuilder(IApplicationDbContext db)
{
    public async Task<Dictionary<long, CitationDto>> BuildAsync(long projectId, IEnumerable<(int Ordinal, long ChunkId, decimal? Score)> refs, CancellationToken ct)
    {
        var list = refs.ToList();
        var ids = list.Select(r => r.ChunkId).Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<long, CitationDto>();

        var rows = await db.DocumentChunks.AsNoTracking()
            .Where(c => c.ProjectId == projectId && ids.Contains(c.Id))
            .Select(c => new
            {
                c.Id,
                c.SourceLocatorJson,
                VersionId = c.DocumentVersionId,
                c.DocumentVersion!.VersionNo,
                c.DocumentVersion.DocumentId,
                Title = c.DocumentVersion.Document!.Title,
                Revoked = c.DocumentVersion.Document.IsRevoked
            })
            .ToListAsync(ct);
        var byId = rows.ToDictionary(r => r.Id);

        var result = new Dictionary<long, CitationDto>();
        foreach (var (ordinal, chunkId, score) in list)
        {
            if (!byId.TryGetValue(chunkId, out var r))
            {
                result[chunkId] = new CitationDto(ordinal, chunkId, 0, 0, "Unavailable source", 0, string.Empty, score, false);
                continue;
            }
            result[chunkId] = new CitationDto(ordinal, chunkId, r.DocumentId, r.VersionId, r.Revoked ? "Revoked source" : r.Title,
                r.VersionNo, r.Revoked ? string.Empty : SourceLocation.FromJson(r.SourceLocatorJson).ToLabel(), score, !r.Revoked);
        }
        return result;
    }
}
