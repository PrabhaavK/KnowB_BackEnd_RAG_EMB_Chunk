using System.Net;
using System.Text;
using System.Text.Json;
using KnowledgeBase.Infrastructure.Embeddings;

namespace KnowledgeBase.Tests.Embeddings;

public sealed class ApiEmbeddingServiceTests
{
    [Fact]
    public async Task EmbedDocumentsAndQuery_AddsProviderPrefixes()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            CreateGroqResponse([CreateGroqVector(0, [3, 4, 0])]));
        var service = CreateService(handler, batchSize: 4, dimensions: 3);

        await service.EmbedDocumentsAsync(["document text"], CancellationToken.None);
        await service.EmbedQueryAsync("question text", CancellationToken.None);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(
            new[] { "search_document: document text" },
            ReadInput(handler.Requests[0].Body, "input"));
        Assert.Equal(
            new[] { "search_query: question text" },
            ReadInput(handler.Requests[1].Body, "input"));
    }

    [Fact]
    public async Task EmbedDocuments_WhenInputExceedsBatchSize_SendsBoundedBatchesInOrder()
    {
        var handler = new FakeHttpMessageHandler((request, _) =>
        {
            var inputs = ReadInput(request.Body, "input");
            var vectors = inputs.Select((_, index) =>
                CreateGroqVector(index, [3, 4, 0])).ToArray();
            return CreateGroqResponse(vectors);
        });
        var service = CreateService(handler, batchSize: 2, dimensions: 3);

        var result = await service.EmbedDocumentsAsync(
            ["first", "second", "third", "fourth", "fifth"],
            CancellationToken.None);

        Assert.Equal(new[] { 2, 2, 1 }, handler.Requests
            .Select(request => ReadInput(request.Body, "input").Length));
        Assert.Equal(
            new[] { "search_document: first", "search_document: second" },
            ReadInput(handler.Requests[0].Body, "input"));
        Assert.Equal(
            new[] { "search_document: third", "search_document: fourth" },
            ReadInput(handler.Requests[1].Body, "input"));
        Assert.Equal(
            new[] { "search_document: fifth" },
            ReadInput(handler.Requests[2].Body, "input"));
        Assert.Equal(5, result.Count);
        Assert.Equal(new[] { 0.6f, 0.8f, 0f }, result[0]);
    }

    [Fact]
    public async Task EmbedQuery_WhenProviderReturnsUnexpectedDimensions_Throws()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            CreateGroqResponse([CreateGroqVector(0, [1, 2])]));
        var service = CreateService(handler, batchSize: 2, dimensions: 3);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => service.EmbedQueryAsync("question", CancellationToken.None));

        Assert.Contains("dimension", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EmbedQuery_WhenProviderReturnsError_ThrowsWithStatusWithoutResponseBody()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("provider error details")
            });
        var service = CreateService(handler, batchSize: 2, dimensions: 3);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => service.EmbedQueryAsync("question", CancellationToken.None));

        Assert.Equal(HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.DoesNotContain("provider error details", exception.Message);
    }

    [Fact]
    public async Task EmbedQuery_WithHuggingFaceProvider_UsesModelEndpointAndNormalizesVector()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[3,4,0]", Encoding.UTF8, "application/json")
            });
        var service = CreateService(
            handler,
            provider: "HuggingFace",
            baseUrl: "https://router.huggingface.co/hf-inference",
            model: "nomic-ai/nomic-embed-text-v1.5",
            dimensions: 3);

        var embedding = await service.EmbedQueryAsync("question", CancellationToken.None);

        Assert.Equal(
            "https://router.huggingface.co/hf-inference/models/nomic-ai/nomic-embed-text-v1.5",
            handler.Requests[0].Uri);
        Assert.Equal("search_query: question", ReadInput(handler.Requests[0].Body, "inputs")[0]);
        Assert.Equal(new[] { 0.6f, 0.8f, 0f }, embedding);
    }

    private static ApiEmbeddingService CreateService(
        FakeHttpMessageHandler handler,
        int batchSize = 16,
        int dimensions = 768,
        string provider = "Groq",
        string baseUrl = "https://api.groq.com/openai/v1",
        string model = "nomic-embed-text-v1_5")
    {
        var options = new EmbeddingOptions
        {
            Provider = provider,
            BaseUrl = baseUrl,
            Model = model,
            ApiKey = "test-api-key",
            Dimensions = dimensions,
            BatchSize = batchSize
        };
        return new ApiEmbeddingService(new HttpClient(handler), options);
    }

    private static HttpResponseMessage CreateGroqResponse(
        IReadOnlyList<object> vectors)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { data = vectors }),
                Encoding.UTF8,
                "application/json")
        };
    }

    private static object CreateGroqVector(int index, float[] vector)
    {
        return new { index, embedding = vector };
    }

    private static string[] ReadInput(string body, string propertyName)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty(propertyName)
            .EnumerateArray()
            .Select(value => value.GetString()!)
            .ToArray();
    }

    private sealed class FakeHttpMessageHandler(
        Func<CapturedRequest, CancellationToken, HttpResponseMessage> responseFactory)
        : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            var capturedRequest = new CapturedRequest(
                request.RequestUri!.ToString(),
                body);
            Requests.Add(capturedRequest);
            return responseFactory(capturedRequest, cancellationToken);
        }
    }

    private sealed record CapturedRequest(string Uri, string Body);
}
