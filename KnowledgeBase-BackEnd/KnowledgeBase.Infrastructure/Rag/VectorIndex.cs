using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using KnowledgeBase.Application.Abstractions.AI;
using KnowledgeBase.Application.Abstractions.Indexing;
using KnowledgeBase.Application.Abstractions.Documents;
using KnowledgeBase.Domain.Entities.Documents;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KnowledgeBase.Infrastructure.Rag;

public static class VectorCodec
{
    public static byte[] ToBytes(float[] v) => MemoryMarshal.AsBytes(v.AsSpan()).ToArray();

    public static float[] FromBytes(byte[] bytes) => MemoryMarshal.Cast<byte, float>(bytes).ToArray();

    /// <summary>Deterministic point id = UUID derived from (profile, chunk) so re-index upserts are idempotent.</summary>
    public static Guid PointId(long profileId, long chunkId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"kb:{profileId}:{chunkId}"));
        var bytes = hash[..16];
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50); // version-5 style marker
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes);
    }
}

/// <summary>Active embedding profile (model + dimensions + chunker). Cached; refreshed by the bootstrapper.</summary>
public sealed class EmbeddingProfileProvider(IDbContextFactory<ApplicationDbContext> factory)
{
    private EmbeddingProfile? _active;

    public async Task<EmbeddingProfile> GetActiveAsync(CancellationToken ct)
    {
        if (_active is not null) return _active;
        await using var db = await factory.CreateDbContextAsync(ct);
        _active = await db.EmbeddingProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.IsActive, ct)
                  ?? throw new AiProviderException("embedding_profile_missing", "No active embedding profile is configured.", false);
        return _active;
    }

    public void Reset() => _active = null;

    /// <summary>
    /// Ensures a profile matching the configured model/dimensions/chunker is active. When it changes, every
    /// published version is queued for re-indexing (new profile, new vectors; old vectors remain until cleanup).
    /// </summary>
    public async Task<bool> EnsureActiveAsync(string modelName, int dimensions, string chunkerVersion, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var active = await db.EmbeddingProfiles.FirstOrDefaultAsync(p => p.IsActive, ct);
        if (active is not null && active.ModelName == modelName && active.Dimensions == dimensions && active.ChunkerVersion == chunkerVersion)
        {
            _active = active;
            return false;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var target = await db.EmbeddingProfiles.FirstOrDefaultAsync(p => p.ModelName == modelName && p.ModelRevision == "1"
            && p.Dimensions == dimensions && p.ChunkerVersion == chunkerVersion, ct);
        if (active is not null)
        {
            active.Deactivate();
            await db.SaveChangesAsync(ct);
        }
        if (target is null)
        {
            target = EmbeddingProfile.Create(modelName, "1", dimensions, chunkerVersion);
            db.EmbeddingProfiles.Add(target);
        }
        target.Activate();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        _active = target;
        return active is not null;
    }
}

/// <summary>
/// Default vector index: vectors live in kb.ChunkEmbeddings (SQL), ranked in memory with a per-project cache.
/// Scope (project + profile) is always server-derived; results are rechecked against SQL by the retriever.
/// Suitable for PoC scale (tens of thousands of chunks per project). Swap for Qdrant via IVectorIndex later.
/// </summary>
public sealed class SqlVectorIndex(IDbContextFactory<ApplicationDbContext> factory, ILogger<SqlVectorIndex> logger) : IVectorIndex
{
    private sealed record Entry(long[] ChunkIds, float[][] Vectors);

    private readonly ConcurrentDictionary<(long ProjectId, long ProfileId), Entry> _cache = new();

    public async Task UpsertAsync(long projectId, long profileId, IReadOnlyList<VectorRecord> records, CancellationToken ct)
    {
        if (records.Count == 0) return;
        await using var db = await factory.CreateDbContextAsync(ct);
        var ids = records.Select(r => r.ChunkId).ToList();
        var existing = await db.ChunkEmbeddings.Where(e => e.ProfileId == profileId && ids.Contains(e.ChunkId)).ToDictionaryAsync(e => e.ChunkId, ct);
        var now = DateTime.UtcNow;
        foreach (var r in records)
        {
            var bytes = VectorCodec.ToBytes(r.Vector);
            if (existing.TryGetValue(r.ChunkId, out var e)) e.Reindex(bytes, now);
            else db.ChunkEmbeddings.Add(ChunkEmbedding.Indexed(projectId, r.ChunkId, profileId, VectorCodec.PointId(profileId, r.ChunkId), bytes, now));
        }
        await db.SaveChangesAsync(ct);
        Invalidate(projectId);
    }

    public async Task<IReadOnlyList<VectorHit>> SearchAsync(long projectId, long profileId, float[] query, int topK, CancellationToken ct)
    {
        var entry = _cache.TryGetValue((projectId, profileId), out var cached) ? cached : await LoadAsync(projectId, profileId, ct);
        if (entry.ChunkIds.Length == 0) return [];

        var scores = new (long Id, double Score)[entry.ChunkIds.Length];
        for (var i = 0; i < entry.ChunkIds.Length; i++)
        {
            var v = entry.Vectors[i];
            if (v.Length != query.Length) { scores[i] = (entry.ChunkIds[i], double.MinValue); continue; }
            double dot = 0;
            for (var d = 0; d < v.Length; d++) dot += v[d] * query[d];
            scores[i] = (entry.ChunkIds[i], dot);
        }
        return scores.Where(s => s.Score > double.MinValue).OrderByDescending(s => s.Score).Take(topK)
            .Select(s => new VectorHit(s.Id, s.Score)).ToList();
    }

    public async Task<int> DeleteByVersionAsync(long projectId, long versionId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var chunkIds = db.DocumentChunks.Where(c => c.ProjectId == projectId && c.DocumentVersionId == versionId).Select(c => c.Id);
        var rows = await db.ChunkEmbeddings.Where(e => e.ProjectId == projectId && chunkIds.Contains(e.ChunkId) && e.Status != EmbeddingStatus.Deleted).ToListAsync(ct);
        foreach (var r in rows) r.MarkDeleted();
        await db.SaveChangesAsync(ct);
        Invalidate(projectId);
        return rows.Count;
    }

    public void Invalidate(long projectId)
    {
        foreach (var key in _cache.Keys.Where(k => k.ProjectId == projectId).ToList()) _cache.TryRemove(key, out _);
    }

    private async Task<Entry> LoadAsync(long projectId, long profileId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await db.ChunkEmbeddings.AsNoTracking()
            .Where(e => e.ProjectId == projectId && e.ProfileId == profileId && e.Status == EmbeddingStatus.Indexed && e.Vector != null)
            .Select(e => new { e.ChunkId, e.Vector })
            .ToListAsync(ct);
        var entry = new Entry(rows.Select(r => r.ChunkId).ToArray(), rows.Select(r => VectorCodec.FromBytes(r.Vector!)).ToArray());
        _cache[(projectId, profileId)] = entry;
        logger.LogDebug("Loaded {Count} vectors for project {ProjectId}", entry.ChunkIds.Length, projectId);
        return entry;
    }
}
