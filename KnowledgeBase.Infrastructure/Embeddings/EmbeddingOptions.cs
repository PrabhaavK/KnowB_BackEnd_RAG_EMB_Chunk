namespace KnowledgeBase.Infrastructure.Embeddings;

public sealed class EmbeddingOptions
{
    public const string SectionName = "Ai:Embedding";

    public string Provider { get; set; } = "Groq";
    public string BaseUrl { get; set; } = "https://api.groq.com/openai/v1";
    public string Model { get; set; } = "nomic-embed-text-v1_5";
    public string ApiKey { get; set; } = string.Empty;
    public int Dimensions { get; set; } = 768;
    public int BatchSize { get; set; } = 16;
    public string DocumentPrefix { get; set; } = "search_document: ";
    public string QueryPrefix { get; set; } = "search_query: ";
    public int TimeoutSeconds { get; set; } = 60;
    public int MaxConcurrency { get; set; } = 1;

    public bool IsValid()
    {
        return (string.Equals(Provider, "Groq", StringComparison.OrdinalIgnoreCase)
                || string.Equals(Provider, "HuggingFace", StringComparison.OrdinalIgnoreCase))
            && Uri.TryCreate(BaseUrl, UriKind.Absolute, out var baseUri)
            && (baseUri.Scheme == Uri.UriSchemeHttp || baseUri.Scheme == Uri.UriSchemeHttps)
            && !string.IsNullOrWhiteSpace(Model)
            && !string.IsNullOrWhiteSpace(ApiKey)
            && Dimensions > 0
            && BatchSize > 0
            && TimeoutSeconds > 0
            && MaxConcurrency > 0;
    }

    public void Validate()
    {
        if (!IsValid())
        {
            throw new InvalidOperationException(
                "Embedding provider configuration is invalid. Check the provider, endpoint, model, API key, dimensions, batch size, timeout, and concurrency settings.");
        }
    }
}
