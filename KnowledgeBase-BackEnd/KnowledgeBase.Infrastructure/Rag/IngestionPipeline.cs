using System.Security.Cryptography;
using System.Text;
using KnowledgeBase.Application.Abstractions.AI;
using KnowledgeBase.Application.Abstractions.Documents;
using KnowledgeBase.Application.Abstractions.Indexing;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Domain.Entities.Documents;
using KnowledgeBase.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KnowledgeBase.Infrastructure.Rag;

/// <summary>
/// Read staged file → verify hash → extract → chunk → persist chunks → embed in bounded batches →
/// upsert deterministic vectors → mark Ready + publish (only after index success, lease-checked).
/// Chunks are immutable once created: retries and re-index jobs re-embed existing chunks.
/// </summary>
public sealed class IngestionPipeline(IApplicationDbContext db, IFileStore files, IDocumentExtractor extractor, IChunker chunker,
    IEmbeddingService embeddings, IVectorIndex index, EmbeddingProfileProvider profiles, IClock clock,
    ILogger<IngestionPipeline> logger) : IIngestionPipeline
{
    public async Task RunAsync(ClaimedJob job, IJobProgressReporter progress, CancellationToken ct)
    {
        var versionId = job.DocumentVersionId ?? throw new UnsupportedDocumentException("bad_job", "Job has no document version.");
        var version = await db.DocumentVersions.Include(v => v.Document)
                          .FirstOrDefaultAsync(v => v.Id == versionId && v.ProjectId == job.ProjectId, ct)
                      ?? throw new UnsupportedDocumentException("version_missing", "Document version no longer exists.");
        if (version.Document!.IsRevoked) throw new UnsupportedDocumentException("revoked", "Document was revoked.");

        try
        {
            version.StartProcessing();
            await db.SaveChangesAsync(ct);
            await progress.ReportAsync(5, "Starting", ct);

            var chunkCount = await db.DocumentChunks.CountAsync(c => c.DocumentVersionId == versionId, ct);
            if (chunkCount == 0) chunkCount = await ExtractAndChunkAsync(version, progress, ct);
            else await progress.ReportAsync(30, "Reusing extracted chunks", ct);

            var profile = await profiles.GetActiveAsync(ct);
            var chunks = await db.DocumentChunks.AsNoTracking().Where(c => c.DocumentVersionId == versionId)
                .OrderBy(c => c.Ordinal).Select(c => new { c.Id, c.Content }).ToListAsync(ct);

            var records = new List<VectorRecord>(chunks.Count);
            var batchSize = 32;
            for (var i = 0; i < chunks.Count; i += batchSize)
            {
                var batch = chunks.Skip(i).Take(batchSize).ToList();
                var vectors = await embeddings.EmbedDocumentsAsync(batch.Select(c => c.Content).ToList(), ct);
                if (vectors.Count != batch.Count) throw new AiProviderException("embedding_count_mismatch", "Embedding count mismatch.", true);
                records.AddRange(batch.Select((c, k) => new VectorRecord(c.Id, vectors[k])));
                var pct = 30 + (int)(60.0 * Math.Min(chunks.Count, i + batch.Count) / Math.Max(1, chunks.Count));
                await progress.ReportAsync(pct, $"Embedding {Math.Min(chunks.Count, i + batch.Count)}/{chunks.Count} chunks", ct);
            }

            await progress.ReportAsync(92, "Indexing vectors", ct);
            await index.UpsertAsync(job.ProjectId, profile.Id, records, ct);

            // Final fenced check: a stale worker must not publish.
            await progress.ReportAsync(97, "Publishing", ct);
            var document = await db.Documents.Include(d => d.Versions).FirstAsync(d => d.Id == version.DocumentId, ct);
            var tracked = document.Versions.First(v => v.Id == versionId);
            if (document.IsRevoked) throw new UnsupportedDocumentException("revoked", "Document was revoked during processing.");
            tracked.MarkReady(clock.UtcNow);
            document.Publish(tracked);
            await db.SaveChangesAsync(ct);
            index.Invalidate(job.ProjectId);
            logger.LogInformation("Indexed version {VersionId}: {Chunks} chunks with profile {Profile}", versionId, chunkCount, profile.ModelName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not LeaseLostException)
        {
            var code = ex switch
            {
                UnsupportedDocumentException u => u.Code,
                AiProviderException a => a.Code,
                _ => "ingestion_failed"
            };
            await MarkFailedAsync(versionId, code);
            throw;
        }
    }

    public async Task CleanupAsync(ClaimedJob job, CancellationToken ct)
    {
        if (job.DocumentVersionId is not { } versionId) return;
        var removed = await index.DeleteByVersionAsync(job.ProjectId, versionId, ct);
        logger.LogInformation("Cleanup for version {VersionId}: {Removed} vectors marked deleted", versionId, removed);
    }

    private async Task<int> ExtractAndChunkAsync(DocumentVersion version, IJobProgressReporter progress, CancellationToken ct)
    {
        await progress.ReportAsync(10, "Verifying file", ct);
        byte[] bytes;
        await using (var stream = await files.OpenReadAsync(version.StorageKey, ct))
        using (var ms = new MemoryStream())
        {
            await stream.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), version.ContentHash))
            throw new UnsupportedDocumentException("hash_mismatch", "Stored file does not match its recorded hash.");

        await progress.ReportAsync(15, "Extracting text", ct);
        ExtractedDocument extracted;
        using (var ms = new MemoryStream(bytes))
            extracted = await extractor.ExtractAsync(ms, version.OriginalFileName, version.MimeType, ct);
        foreach (var w in extracted.Warnings) logger.LogInformation("Extraction warning for version {VersionId}: {Warning}", version.Id, w);

        await progress.ReportAsync(25, "Chunking", ct);
        var drafts = chunker.Chunk(extracted.Blocks);
        if (drafts.Count == 0) throw new UnsupportedDocumentException("no_chunks", "No content could be chunked.");

        var now = clock.UtcNow;
        foreach (var batch in drafts.Chunk(200))
        {
            foreach (var d in batch)
                db.DocumentChunks.Add(DocumentChunk.Create(version.ProjectId, version.Id, d.Ordinal, d.TokenCount, d.Text,
                    SHA256.HashData(Encoding.UTF8.GetBytes(d.Text)), d.SourceLocatorJson, now));
            await db.SaveChangesAsync(ct);
        }
        await progress.ReportAsync(30, $"Created {drafts.Count} chunks", ct);
        return drafts.Count;
    }

    private async Task MarkFailedAsync(long versionId, string code)
    {
        try
        {
            var v = await db.DocumentVersions.FirstOrDefaultAsync(x => x.Id == versionId, CancellationToken.None);
            if (v is null) return;
            v.MarkFailed(code);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not mark version {VersionId} as failed", versionId);
        }
    }
}
