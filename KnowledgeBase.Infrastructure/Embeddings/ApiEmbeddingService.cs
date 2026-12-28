using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using KnowledgeBase.Application.Abstractions;

namespace KnowledgeBase.Infrastructure.Embeddings;

public sealed class ApiEmbeddingService : IEmbeddingService
{
    private readonly HttpClient _httpClient;
    private readonly EmbeddingOptions _options;
    private readonly SemaphoreSlim _concurrencyLimiter;
    private readonly Uri _endpoint;
    private readonly bool _isGroq;

    public ApiEmbeddingService(
        HttpClient httpClient,
        Microsoft.Extensions.Options.IOptions<EmbeddingOptions> options,
        SemaphoreSlim concurrencyLimiter)
        : this(httpClient, options.Value, concurrencyLimiter)
    {
    }

    public ApiEmbeddingService(HttpClient httpClient, EmbeddingOptions options)
        : this(httpClient, options, CreateConcurrencyLimiter(options))
    {
    }

    private ApiEmbeddingService(
        HttpClient httpClient,
        EmbeddingOptions options,
        SemaphoreSlim concurrencyLimiter)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(concurrencyLimiter);
        options.Validate();

        _httpClient = httpClient;
        _options = options;
        _httpClient.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        _concurrencyLimiter = concurrencyLimiter;
        _isGroq = string.Equals(options.Provider, "Groq", StringComparison.OrdinalIgnoreCase);
        _endpoint = CreateEndpoint(options, _isGroq);
    }

    public async Task<IReadOnlyList<float[]>> EmbedDocumentsAsync(
        IReadOnlyList<string> documents,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ValidateInputs(documents);

        if (documents.Count == 0)
        {
            return [];
        }

        var embeddings = new float[documents.Count][];
        for (var offset = 0; offset < documents.Count; offset += _options.BatchSize)
        {
            var batchCount = Math.Min(_options.BatchSize, documents.Count - offset);
            var inputs = new string[batchCount];
            for (var index = 0; index < batchCount; index++)
            {
                inputs[index] = _options.DocumentPrefix + documents[offset + index];
            }

            var batchEmbeddings = await EmbedBatchAsync(inputs, cancellationToken);
            for (var index = 0; index < batchCount; index++)
            {
                embeddings[offset + index] = batchEmbeddings[index];
            }
        }

        return embeddings;
    }

    public async Task<float[]> EmbedQueryAsync(
        string query,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var embeddings = await EmbedBatchAsync(
            [_options.QueryPrefix + query],
            cancellationToken);
        return embeddings[0];
    }

    private async Task<IReadOnlyList<float[]>> EmbedBatchAsync(
        IReadOnlyList<string> inputs,
        CancellationToken cancellationToken)
    {
        await _concurrencyLimiter.WaitAsync(cancellationToken);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
            request.Content = _isGroq
                ? JsonContent.Create(new GroqEmbeddingRequest(_options.Model, inputs))
                : JsonContent.Create(new HuggingFaceEmbeddingRequest(inputs));

            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    $"The {_options.Provider} embedding provider returned HTTP {(int)response.StatusCode}.",
                    null,
                    response.StatusCode);
            }

            return _isGroq
                ? await ReadGroqResponseAsync(response, inputs.Count, cancellationToken)
                : await ReadHuggingFaceResponseAsync(response, inputs.Count, cancellationToken);
        }
        finally
        {
            _concurrencyLimiter.Release();
        }
    }

    private async Task<IReadOnlyList<float[]>> ReadGroqResponseAsync(
        HttpResponseMessage response,
        int expectedCount,
        CancellationToken cancellationToken)
    {
        var result = await response.Content.ReadFromJsonAsync<GroqEmbeddingResponse>(
            cancellationToken: cancellationToken);

        if (result?.Data is null || result.Data.Count != expectedCount)
        {
            throw new InvalidDataException(
                $"The {_options.Provider} embedding provider returned an unexpected number of vectors.");
        }

        var ordered = new float[expectedCount][];
        foreach (var item in result.Data)
        {
            if (item.Index < 0 || item.Index >= expectedCount || ordered[item.Index] is not null)
            {
                throw new InvalidDataException(
                    $"The {_options.Provider} embedding provider returned invalid vector indexes.");
            }

            ordered[item.Index] = Normalize(item.Embedding);
        }

        return ordered;
    }

    private async Task<IReadOnlyList<float[]>> ReadHuggingFaceResponseAsync(
        HttpResponseMessage response,
        int expectedCount,
        CancellationToken cancellationToken)
    {
        using var document = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);
        var root = document.RootElement;
        var vectors = new List<float[]>(expectedCount);

        if (expectedCount == 1 && IsVector(root))
        {
            vectors.Add(ParseVector(root));
        }
        else if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray())
            {
                vectors.Add(ParseVector(item));
            }
        }
        else
        {
            throw new InvalidDataException(
                "The Hugging Face embedding provider returned an invalid response.");
        }

        if (vectors.Count != expectedCount)
        {
            throw new InvalidDataException(
                "The Hugging Face embedding provider returned an unexpected number of vectors.");
        }

        return vectors.Select(Normalize).ToArray();
    }

    private float[] Normalize(float[]? vector)
    {
        if (vector is null || vector.Length != _options.Dimensions)
        {
            throw new InvalidDataException(
                $"The embedding provider returned a vector with an unexpected dimension; expected {_options.Dimensions}.");
        }

        double squaredNorm = 0;
        foreach (var value in vector)
        {
            if (!float.IsFinite(value))
            {
                throw new InvalidDataException("The embedding provider returned a non-finite vector value.");
            }

            squaredNorm += (double)value * value;
        }

        if (squaredNorm == 0)
        {
            throw new InvalidDataException("The embedding provider returned a zero vector.");
        }

        var norm = Math.Sqrt(squaredNorm);
        return vector.Select(value => (float)(value / norm)).ToArray();
    }

    private static bool IsVector(JsonElement element)
    {
        return element.ValueKind == JsonValueKind.Array
            && element.GetArrayLength() > 0
            && element[0].ValueKind == JsonValueKind.Number;
    }

    private static float[] ParseVector(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException(
                "The Hugging Face embedding provider returned a vector in an invalid format.");
        }

        try
        {
            return element.EnumerateArray().Select(value => value.GetSingle()).ToArray();
        }
        catch (InvalidOperationException exception)
        {
            throw new InvalidDataException(
                "The Hugging Face embedding provider returned a vector in an invalid format.",
                exception);
        }
    }

    private static void ValidateInputs(IReadOnlyList<string> inputs)
    {
        for (var index = 0; index < inputs.Count; index++)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(inputs[index], $"inputs[{index}]");
        }
    }

    private static Uri CreateEndpoint(EmbeddingOptions options, bool isGroq)
    {
        var baseUrl = options.BaseUrl.EndsWith("/", StringComparison.Ordinal)
            ? options.BaseUrl
            : options.BaseUrl + "/";
        var path = isGroq
            ? "embeddings"
            : "models/" + string.Join(
                "/",
                options.Model.Split('/').Select(Uri.EscapeDataString));
        return new Uri(new Uri(baseUrl), path);
    }

    private static SemaphoreSlim CreateConcurrencyLimiter(EmbeddingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        return new SemaphoreSlim(options.MaxConcurrency);
    }

    private sealed record GroqEmbeddingRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("input")] IReadOnlyList<string> Input);

    private sealed record HuggingFaceEmbeddingRequest(
        [property: JsonPropertyName("inputs")] IReadOnlyList<string> Inputs);

    private sealed class GroqEmbeddingResponse
    {
        [JsonPropertyName("data")]
        public List<GroqEmbeddingData>? Data { get; init; }
    }

    private sealed class GroqEmbeddingData
    {
        [JsonPropertyName("index")]
        public int Index { get; init; }

        [JsonPropertyName("embedding")]
        public float[]? Embedding { get; init; }
    }
}
