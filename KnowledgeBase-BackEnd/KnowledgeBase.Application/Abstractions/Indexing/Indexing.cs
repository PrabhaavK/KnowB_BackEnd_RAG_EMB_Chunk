using KnowledgeBase.Application.Abstractions.Persistence;

namespace KnowledgeBase.Application.Abstractions.Indexing;

/// <summary>
/// Vector index port. The default adapter stores vectors in kb.ChunkEmbeddings (SQL) and ranks in memory,
/// so no extra vector server is required. Payload scope (project/profile) is always server-derived.
/// </summary>
public interface IVectorIndex
{
    Task UpsertAsync(long projectId, long profileId, IReadOnlyList<VectorRecord> records, CancellationToken ct);
    Task<IReadOnlyList<VectorHit>> SearchAsync(long projectId, long profileId, float[] query, int topK, CancellationToken ct);
    Task<int> DeleteByVersionAsync(long projectId, long versionId, CancellationToken ct);
    void Invalidate(long projectId);
}

public sealed record VectorRecord(long ChunkId, float[] Vector);

public sealed record VectorHit(long ChunkId, double Score);

/// <summary>Extract → chunk → embed → index → Ready, reporting progress through the job lease.</summary>
public interface IIngestionPipeline
{
    Task RunAsync(ClaimedJob job, IJobProgressReporter progress, CancellationToken ct);
    Task CleanupAsync(ClaimedJob job, CancellationToken ct);
}

/// <summary>Persists progress (renewing the lease) and notifies subscribers. Throws if cancelled or lease lost.</summary>
public interface IJobProgressReporter
{
    Task ReportAsync(int percent, string stage, CancellationToken ct);
}

/// <summary>Thrown when a worker loses its lease; the work must stop without finalizing.</summary>
public sealed class LeaseLostException(long jobId) : Exception($"Lease lost for job {jobId}.");
