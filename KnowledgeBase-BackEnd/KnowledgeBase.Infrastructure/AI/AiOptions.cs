namespace KnowledgeBase.Infrastructure.AI;

/// <summary>Ai:Chat — Groq (OpenAI-compatible) chat completions.</summary>
public sealed class ChatModelOptions
{
    public const string Section = "Ai:Chat";
    public string Provider { get; set; } = "Groq";
    public string BaseUrl { get; set; } = "https://api.groq.com/openai/v1";
    public string Model { get; set; } = "llama-3.3-70b-versatile";
    /// <summary>Set via user-secrets (Ai:Chat:ApiKey) or the GROQ_API_KEY environment variable.</summary>
    public string? ApiKey { get; set; }
    public int TimeoutSeconds { get; set; } = 120;
    public int MaxConcurrency { get; set; } = 2;
    public int MaxRetries { get; set; } = 2;
    public int MaxOutputTokens { get; set; } = 2048;
}

/// <summary>
/// Ai:Embedding — Provider values:
///   Nomic       → https://api-atlas.nomic.ai/v1/embedding/text (free tier, nomic-embed-text-v1.5)
///   Groq / OpenAI / OpenAICompatible / Jina → POST {BaseUrl}/embeddings
///   HuggingFace → https://router.huggingface.co/hf-inference/models/{Model}/pipeline/feature-extraction
///   Local       → offline feature-hashing embeddings (no API; lower quality, good for demos/tests)
/// When the selected provider has no API key, the service falls back to Local and logs a warning.
/// </summary>
public sealed class EmbeddingOptions
{
    public const string Section = "Ai:Embedding";
    public string Provider { get; set; } = "Nomic";
    public string? BaseUrl { get; set; }
    public string Model { get; set; } = "nomic-embed-text-v1.5";
    public string? ApiKey { get; set; }
    public int Dimensions { get; set; } = 768;
    public int BatchSize { get; set; } = 16;
    public string DocumentPrefix { get; set; } = "search_document: ";
    public string QueryPrefix { get; set; } = "search_query: ";
    public int TimeoutSeconds { get; set; } = 60;
    public int MaxConcurrency { get; set; } = 1;
    public int MaxRetries { get; set; } = 3;
}

public sealed class AgentOptions
{
    public const string Section = "Ai:Agents";
    public int MaxSteps { get; set; } = 14;
    public int MaxTotalTokens { get; set; } = 120_000;
    public int MaxEvidenceCharacters { get; set; } = 16_000;
    public bool LlmValidation { get; set; } = true;
}
