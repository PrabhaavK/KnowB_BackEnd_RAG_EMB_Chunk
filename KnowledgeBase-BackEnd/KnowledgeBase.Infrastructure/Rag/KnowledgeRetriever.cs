using System.Text.RegularExpressions;
using KnowledgeBase.Application.Abstractions.AI;
using KnowledgeBase.Application.Abstractions.Indexing;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KnowledgeBase.Infrastructure.Rag;

/// <summary>
/// Embed question → scoped vector search → SQL recheck (project, published + Ready version, not revoked,
/// Indexed under the active profile) → threshold, de-duplicate, top-k. Falls back to lexical search
/// when the embedding service is unavailable so chat degrades instead of failing.
/// </summary>
public sealed partial class KnowledgeRetriever(IApplicationDbContext db, IEmbeddingService embeddings, IVectorIndex index,
    EmbeddingProfileProvider profiles, ILogger<KnowledgeRetriever> logger) : IKnowledgeRetriever
{
    public async Task<IReadOnlyList<RetrievedPassage>> RetrieveAsync(RetrievalRequest request, CancellationToken ct)
    {
        var topK = Math.Clamp(request.TopK, 1, 20);
        List<(long ChunkId, double Score)> candidates;
        var lexical = false;
        try
        {
            var profile = await profiles.GetActiveAsync(ct);
            var vector = await embeddings.EmbedQueryAsync(request.Query, ct);
            var hits = await index.SearchAsync(request.ProjectId, profile.Id, vector, topK * 4, ct);
            candidates = hits.Where(h => h.Score >= request.MinScore).Select(h => (h.ChunkId, h.Score)).ToList();
        }
        catch (AiProviderException ex)
        {
            logger.LogWarning("Vector retrieval unavailable ({Code}); using lexical fallback", ex.Code);
            candidates = await LexicalAsync(request, topK * 3, ct);
            lexical = true;
        }

        if (!lexical && candidates.Count < Math.Max(2, topK / 2))
        {
            // Hybrid top-up for exact identifiers (error codes, class names) that embeddings can miss.
            var extra = await LexicalAsync(request, topK, ct);
            candidates.AddRange(extra.Where(e => candidates.All(c => c.ChunkId != e.ChunkId)).Select(e => (e.ChunkId, e.Score * 0.8)));
        }
        if (candidates.Count == 0) return [];

        var ids = candidates.Select(c => c.ChunkId).ToList();
        var docFilter = request.DocumentIds?.ToList();
        var rows = await db.DocumentChunks.AsNoTracking()
            .Where(c => ids.Contains(c.Id) && c.ProjectId == request.ProjectId
                        && c.DocumentVersion!.IsPublished && c.DocumentVersion.Status == DocumentStatus.Ready
                        && !c.DocumentVersion.Document!.IsRevoked
                        && (docFilter == null || docFilter.Contains(c.DocumentVersion.DocumentId)))
            .Select(c => new
            {
                c.Id, c.Content, c.SourceLocatorJson, VersionId = c.DocumentVersionId, c.DocumentVersion!.VersionNo,
                c.DocumentVersion.DocumentId, c.DocumentVersion.OriginalFileName, Title = c.DocumentVersion.Document!.Title
            })
            .ToListAsync(ct);
        var byId = rows.ToDictionary(r => r.Id);

        var result = new List<RetrievedPassage>();
        var seen = new HashSet<string>();
        foreach (var (chunkId, score) in candidates.OrderByDescending(c => c.Score))
        {
            if (!byId.TryGetValue(chunkId, out var r)) continue; // stale, revoked or out of scope → denied
            var fingerprint = r.Content.Length > 160 ? r.Content[..160] : r.Content;
            if (!seen.Add(fingerprint)) continue;
            result.Add(new RetrievedPassage(r.Id, r.DocumentId, r.VersionId, r.Title, r.VersionNo, r.OriginalFileName, r.Content,
                r.SourceLocatorJson, SourceLocation.FromJson(r.SourceLocatorJson).ToLabel(), Math.Round(score, 6)));
            if (result.Count >= topK) break;
        }
        return result;
    }

    private async Task<List<(long ChunkId, double Score)>> LexicalAsync(RetrievalRequest request, int take, CancellationToken ct)
    {
        var terms = WordRegex().Matches(request.Query.ToLowerInvariant()).Select(m => m.Value)
            .Where(w => w.Length >= 4 && !Stop.Contains(w)).Distinct().OrderByDescending(w => w.Length).Take(6).ToList();
        if (terms.Count == 0) return [];

        var hits = new Dictionary<long, int>();
        var docFilter = request.DocumentIds?.ToList();
        foreach (var term in terms)
        {
            var ids = await db.DocumentChunks.AsNoTracking()
                .Where(c => c.ProjectId == request.ProjectId && c.DocumentVersion!.IsPublished && !c.DocumentVersion.Document!.IsRevoked
                            && (docFilter == null || docFilter.Contains(c.DocumentVersion.DocumentId))
                            && c.Content.Contains(term))
                .OrderBy(c => c.Id).Select(c => c.Id).Take(50).ToListAsync(ct);
            foreach (var id in ids) hits[id] = hits.GetValueOrDefault(id) + 1;
        }
        return hits.OrderByDescending(h => h.Value).Take(take)
            .Select(h => (h.Key, 0.3 + 0.4 * h.Value / terms.Count)).ToList();
    }

    private static readonly HashSet<string> Stop = ["what", "which", "where", "when", "does", "this", "that", "with", "from", "have", "about", "there", "their", "into", "should", "would", "could", "explain", "describe"];

    [GeneratedRegex(@"[\p{L}\p{N}_.\-]+")]
    private static partial Regex WordRegex();
}
