namespace KnowledgeBase.Application.Abstractions.AI;

/// <summary>Provider-neutral chat model (Groq / OpenAI-compatible in Infrastructure).</summary>
public interface IChatModel
{
    string ModelName { get; }

    Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatTurn> messages, ChatRequestOptions? options, CancellationToken ct);

    IAsyncEnumerable<string> StreamAsync(IReadOnlyList<ChatTurn> messages, ChatRequestOptions? options, CancellationToken ct);
}

public sealed record ChatTurn(string Role, string Content)
{
    public static ChatTurn System(string content) => new("system", content);
    public static ChatTurn User(string content) => new("user", content);
    public static ChatTurn Assistant(string content) => new("assistant", content);
}

public sealed record ChatRequestOptions(double Temperature = 0.2, int MaxOutputTokens = 1024, bool JsonMode = false);

public sealed record ChatCompletion(string Content, int? InputTokens, int? OutputTokens, string Model);

/// <summary>Embeddings for chunks and queries. Same model, prefixes and dimensions for both.</summary>
public interface IEmbeddingService
{
    /// <summary>Stable identity, e.g. "Nomic:nomic-embed-text-v1.5".</summary>
    string ModelName { get; }
    int Dimensions { get; }

    Task<IReadOnlyList<float[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken ct);
    Task<float[]> EmbedQueryAsync(string text, CancellationToken ct);
}

/// <summary>Raised when the AI provider is unavailable or misconfigured; surfaced as a safe 503.</summary>
public sealed class AiProviderException(string code, string message, bool transient, Exception? inner = null)
    : Exception(message, inner)
{
    public string Code { get; } = code;
    public bool IsTransient { get; } = transient;
}

/// <summary>Authorized, project-scoped retrieval. SQL permission/version state is rechecked after vector search.</summary>
public interface IKnowledgeRetriever
{
    Task<IReadOnlyList<RetrievedPassage>> RetrieveAsync(RetrievalRequest request, CancellationToken ct);
}

public sealed record RetrievalRequest(long ProjectId, string Query, int TopK = 6, double MinScore = 0.0,
    IReadOnlyCollection<long>? DocumentIds = null);

public sealed record RetrievedPassage(long ChunkId, long DocumentId, long VersionId, string DocumentTitle, int VersionNo,
    string FileName, string Content, string SourceLocatorJson, string LocationLabel, double Score);
