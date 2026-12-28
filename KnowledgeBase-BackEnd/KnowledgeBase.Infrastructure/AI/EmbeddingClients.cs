using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KnowledgeBase.Application.Abstractions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Infrastructure.AI;

/// <summary>Provider-specific raw embedding call (no batching/normalization).</summary>
public interface IEmbeddingProvider
{
    string Identity { get; }
    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool isQuery, CancellationToken ct);
}

/// <summary>
/// Facade: selects the configured provider (falling back to Local when no key is configured), batches inputs,
/// bounds concurrency, applies document/query prefixes and L2-normalizes vectors so cosine = dot product.
/// </summary>
public sealed class EmbeddingService : IEmbeddingService
{
    private readonly IEmbeddingProvider _provider;
    private readonly EmbeddingOptions _o;
    private readonly SemaphoreSlim _gate;

    public EmbeddingService(IHttpClientFactory httpFactory, IOptions<EmbeddingOptions> options, IOptions<ChatModelOptions> chat,
        ILogger<EmbeddingService> logger)
    {
        _o = options.Value;
        _gate = new SemaphoreSlim(Math.Max(1, _o.MaxConcurrency));
        _provider = Create(httpFactory, _o, chat.Value, logger);
        logger.LogInformation("Embedding provider: {Provider} ({Dimensions} dims)", _provider.Identity, _o.Dimensions);
    }

    public string ModelName => _provider.Identity;
    public int Dimensions => _o.Dimensions;

    public async Task<IReadOnlyList<float[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        var results = new List<float[]>(texts.Count);
        foreach (var batch in texts.Chunk(Math.Max(1, _o.BatchSize)))
        {
            await _gate.WaitAsync(ct);
            try { results.AddRange((await _provider.EmbedAsync(batch, false, ct)).Select(v => Normalize(v, _o.Dimensions))); }
            finally { _gate.Release(); }
        }
        return results;
    }

    public async Task<float[]> EmbedQueryAsync(string text, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return Normalize((await _provider.EmbedAsync([text], true, ct))[0], _o.Dimensions); }
        finally { _gate.Release(); }
    }

    internal static float[] Normalize(float[] v, int dims)
    {
        // Matryoshka models (nomic v1.5) allow truncation; otherwise require the configured width.
        if (v.Length > dims) v = v[..dims];
        if (v.Length != dims) throw new AiProviderException("embedding_dimension_mismatch", $"Embedding has {v.Length} dimensions; expected {dims}.", false);
        double sum = 0;
        foreach (var x in v) sum += x * x;
        var norm = (float)Math.Sqrt(sum);
        if (norm <= 0) return v;
        var result = new float[v.Length];
        for (var i = 0; i < v.Length; i++) result[i] = v[i] / norm;
        return result;
    }

    private static IEmbeddingProvider Create(IHttpClientFactory f, EmbeddingOptions o, ChatModelOptions chat, ILogger logger)
    {
        var provider = o.Provider.Trim().ToLowerInvariant();
        string? Key(params string[] envVars) =>
            !string.IsNullOrWhiteSpace(o.ApiKey) ? o.ApiKey : envVars.Select(Environment.GetEnvironmentVariable).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        IEmbeddingProvider? selected = provider switch
        {
            "nomic" when Key("NOMIC_API_KEY") is { } k => new NomicEmbeddingProvider(f.CreateClient("embeddings"), o, k),
            "gemini" or "google" when Key("GEMINI_API_KEY", "GOOGLE_API_KEY") is { } k => new GeminiEmbeddingProvider(f.CreateClient("embeddings"), o, k),
            "huggingface" or "hf" when Key("HF_TOKEN", "HUGGINGFACE_API_KEY") is { } k => new HuggingFaceEmbeddingProvider(f.CreateClient("embeddings"), o, k),
            "groq" when (Key("GROQ_API_KEY") ?? chat.ApiKey) is { } k => new OpenAiCompatibleEmbeddingProvider(f.CreateClient("embeddings"), o, k, o.BaseUrl ?? "https://api.groq.com/openai/v1", "Groq"),
            "openai" or "openaicompatible" or "jina" or "together" or "mistral" when Key("EMBEDDING_API_KEY", "OPENAI_API_KEY", "JINA_API_KEY") is { } k =>
                new OpenAiCompatibleEmbeddingProvider(f.CreateClient("embeddings"), o, k, o.BaseUrl ?? "https://api.openai.com/v1", o.Provider),
            "local" => new LocalHashingEmbeddingProvider(o.Dimensions),
            _ => null
        };
        if (selected is not null) return selected;

        logger.LogWarning("Embedding provider '{Provider}' has no API key configured. Falling back to offline Local embeddings. " +
                          "Set Ai:Embedding:ApiKey to use the hosted model (documents re-index automatically on change).", o.Provider);
        return new LocalHashingEmbeddingProvider(o.Dimensions);
    }
}

internal static class EmbeddingHttp
{
    public static async Task<JsonNode> PostAsync(HttpClient http, string url, string apiKey, JsonObject body, EmbeddingOptions o, CancellationToken ct, string? apiKeyHeader = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, o.TimeoutSeconds)));
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
                if (apiKeyHeader is null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                else request.Headers.Add(apiKeyHeader, apiKey);
                using var response = await http.SendAsync(request, timeout.Token);
                var text = await response.Content.ReadAsStringAsync(ct);
                if (response.IsSuccessStatusCode) return JsonNode.Parse(text) ?? throw new AiProviderException("embedding_bad_response", "Empty embedding response.", true);

                var retryable = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500
                                || (response.StatusCode == HttpStatusCode.ServiceUnavailable);
                if (!retryable || attempt >= o.MaxRetries)
                {
                    var mapped = GroqChatModel.Map(response.StatusCode, text);
                    var detail = text.Length > 300 ? text[..300] : text;
                    throw new AiProviderException(mapped.Code.Replace("ai_", "embedding_"),
                        $"{mapped.Message.Replace("AI provider", "embedding provider")} (HTTP {(int)response.StatusCode} from {new Uri(url).Host}: {detail})",
                        mapped.IsTransient);
                }
                var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));
                await Task.Delay(delay > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : delay, ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                if (attempt >= o.MaxRetries) throw new AiProviderException("embedding_timeout", "The embedding service did not respond in time.", true);
            }
            catch (HttpRequestException ex)
            {
                if (attempt >= o.MaxRetries) throw new AiProviderException("embedding_unreachable", "The embedding service is unreachable.", true, ex);
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt + 1)), ct);
            }
        }
    }

    public static float[] ToVector(JsonNode? node) =>
        node is JsonArray arr ? arr.Select(x => x!.GetValue<float>()).ToArray() : throw new AiProviderException("embedding_bad_response", "Malformed embedding vector.", false);
}

/// <summary>Nomic Atlas API (native task types instead of text prefixes).</summary>
public sealed class NomicEmbeddingProvider(HttpClient http, EmbeddingOptions o, string apiKey) : IEmbeddingProvider
{
    private readonly string _model = o.Model.Replace("v1_5", "v1.5");
    public string Identity => $"Nomic:{_model}";

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool isQuery, CancellationToken ct)
    {
        var url = $"{(o.BaseUrl ?? "https://api-atlas.nomic.ai/v1").TrimEnd('/')}/embedding/text";
        var body = new JsonObject
        {
            ["model"] = _model,
            ["texts"] = new JsonArray(texts.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray()),
            ["task_type"] = isQuery ? "search_query" : "search_document",
            ["dimensionality"] = o.Dimensions
        };
        var json = await EmbeddingHttp.PostAsync(http, url, apiKey, body, o, ct);
        var arr = json["embeddings"] as JsonArray ?? throw new AiProviderException("embedding_bad_response", "Nomic response has no embeddings.", false);
        return arr.Select(EmbeddingHttp.ToVector).ToList();
    }
}

/// <summary>OpenAI-compatible /embeddings (Groq, OpenAI, Jina, Together, Mistral, LM Studio...). Uses text prefixes.</summary>
public sealed class OpenAiCompatibleEmbeddingProvider(HttpClient http, EmbeddingOptions o, string apiKey, string baseUrl, string label) : IEmbeddingProvider
{
    public string Identity => $"{label}:{o.Model}";

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool isQuery, CancellationToken ct)
    {
        var prefix = isQuery ? o.QueryPrefix : o.DocumentPrefix;
        var body = new JsonObject
        {
            ["model"] = o.Model,
            ["input"] = new JsonArray(texts.Select(t => (JsonNode)JsonValue.Create(prefix + t)!).ToArray()),
            ["encoding_format"] = "float"
        };
        var json = await EmbeddingHttp.PostAsync(http, $"{baseUrl.TrimEnd('/')}/embeddings", apiKey, body, o, ct);
        var data = json["data"] as JsonArray ?? throw new AiProviderException("embedding_bad_response", "Embedding response has no data.", false);
        return data.OrderBy(d => d?["index"]?.GetValue<int>() ?? 0).Select(d => EmbeddingHttp.ToVector(d?["embedding"])).ToList();
    }
}

/// <summary>
/// Google Gemini API (free tier). gemini-embedding-001 returns 3072 dims by default; outputDimensionality
/// (Matryoshka) shrinks it to the configured size, and the facade re-normalises the vector.
/// </summary>
public sealed class GeminiEmbeddingProvider(HttpClient http, EmbeddingOptions o, string apiKey) : IEmbeddingProvider
{
    private readonly string _model = o.Model.StartsWith("models/") ? o.Model[7..] : o.Model;
    public string Identity => $"Gemini:{_model}";

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool isQuery, CancellationToken ct)
    {
        var baseUrl = (o.BaseUrl ?? "https://generativelanguage.googleapis.com/v1beta").TrimEnd('/');
        var url = $"{baseUrl}/models/{_model}:batchEmbedContents";
        var taskType = isQuery ? "RETRIEVAL_QUERY" : "RETRIEVAL_DOCUMENT";
        var requests = new JsonArray(texts.Select(t => (JsonNode)new JsonObject
        {
            ["model"] = $"models/{_model}",
            ["content"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = t }) },
            ["taskType"] = taskType,
            ["outputDimensionality"] = o.Dimensions
        }).ToArray());
        var json = await EmbeddingHttp.PostAsync(http, url, apiKey, new JsonObject { ["requests"] = requests }, o, ct, "x-goog-api-key");
        var arr = json["embeddings"] as JsonArray ?? throw new AiProviderException("embedding_bad_response", "Gemini response has no embeddings.", false);
        return arr.Select(e => EmbeddingHttp.ToVector(e?["values"])).ToList();
    }
}

/// <summary>Hugging Face Inference (feature-extraction pipeline). Mean-pools token-level outputs when returned.</summary>
public sealed class HuggingFaceEmbeddingProvider(HttpClient http, EmbeddingOptions o, string token) : IEmbeddingProvider
{
    private readonly string _model = o.Model.Contains('/') ? o.Model : "nomic-ai/nomic-embed-text-v1.5";
    public string Identity => $"HuggingFace:{_model}";

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool isQuery, CancellationToken ct)
    {
        var prefix = isQuery ? o.QueryPrefix : o.DocumentPrefix;
        var url = o.BaseUrl ?? $"https://router.huggingface.co/hf-inference/models/{_model}/pipeline/feature-extraction";
        var body = new JsonObject
        {
            ["inputs"] = new JsonArray(texts.Select(t => (JsonNode)JsonValue.Create(prefix + t)!).ToArray()),
            ["normalize"] = true,
            ["truncate"] = true // BGE models accept max 512 tokens; let the server cut longer chunks instead of failing
        };
        var json = await EmbeddingHttp.PostAsync(http, url, token, body, o, ct) as JsonArray
                   ?? throw new AiProviderException("embedding_bad_response", "Unexpected Hugging Face response.", false);
        return json.Select(item =>
        {
            if (item is JsonArray a && a.Count > 0 && a[0] is JsonArray)
            {
                var tokens = a.Select(EmbeddingHttp.ToVector).ToList();
                var pooled = new float[tokens[0].Length];
                foreach (var t in tokens) for (var i = 0; i < pooled.Length; i++) pooled[i] += t[i] / tokens.Count;
                return pooled;
            }
            return EmbeddingHttp.ToVector(item);
        }).ToList();
    }
}

/// <summary>
/// Offline fallback: signed feature hashing of word unigrams + bigrams (log-TF). Deterministic, zero cost,
/// works without network access. Retrieval quality is lexical rather than semantic.
/// </summary>
public sealed partial class LocalHashingEmbeddingProvider(int dimensions) : IEmbeddingProvider
{
    public string Identity => $"Local:hash-{dimensions}";

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, bool isQuery, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<float[]>>(texts.Select(Embed).ToList());

    internal float[] Embed(string text)
    {
        var v = new float[dimensions];
        var words = WordRegex().Matches(text.ToLowerInvariant()).Select(m => m.Value).Where(w => w.Length > 1 && !Stop.Contains(w)).ToList();
        var counts = new Dictionary<string, int>();
        for (var i = 0; i < words.Count; i++)
        {
            Add(words[i]);
            if (i + 1 < words.Count) Add(words[i] + "_" + words[i + 1]);
        }
        foreach (var (feature, count) in counts)
        {
            var h = Fnv1a(feature);
            var index = (int)(h % (uint)dimensions);
            var sign = (h & 0x80000000) == 0 ? 1f : -1f;
            v[index] += sign * (1f + MathF.Log(count));
        }
        return v;

        void Add(string f) => counts[f] = counts.TryGetValue(f, out var c) ? c + 1 : 1;
    }

    private static uint Fnv1a(string s)
    {
        var hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(s)) { hash ^= b; hash *= 16777619u; }
        return hash;
    }

    private static readonly HashSet<string> Stop = ["the", "a", "an", "and", "or", "of", "to", "in", "is", "are", "for", "on", "with", "as", "by", "it", "be", "this", "that", "at", "from", "was", "were", "how", "what", "does", "do"];

    [GeneratedRegex(@"[\p{L}\p{N}_]+")]
    private static partial Regex WordRegex();
}
