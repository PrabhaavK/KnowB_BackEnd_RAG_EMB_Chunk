namespace KnowledgeBase.Application.Abstractions;

public interface IEmbeddingService
{
    Task<IReadOnlyList<float[]>> EmbedDocumentsAsync(
        IReadOnlyList<string> documents,
        CancellationToken cancellationToken);

    Task<float[]> EmbedQueryAsync(
        string query,
        CancellationToken cancellationToken);
}
