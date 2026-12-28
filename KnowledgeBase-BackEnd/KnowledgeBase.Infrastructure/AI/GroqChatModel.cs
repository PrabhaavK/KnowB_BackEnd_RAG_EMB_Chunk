using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KnowledgeBase.Application.Abstractions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Infrastructure.AI;

/// <summary>Bounded concurrency shared by all calls of one provider (protects rate limits and local resources).</summary>
public sealed class ChatConcurrencyLimiter(IOptions<ChatModelOptions> options)
{
    public SemaphoreSlim Gate { get; } = new(Math.Max(1, options.Value.MaxConcurrency));
}

/// <summary>
/// Groq chat completions via the OpenAI-compatible REST API. Supports JSON mode and SSE streaming.
/// Retries transient failures (429/5xx/timeouts) with backoff, but never after the first streamed token,
/// so streamed output is never duplicated.
/// </summary>
public sealed class GroqChatModel(HttpClient http, IOptions<ChatModelOptions> options, ChatConcurrencyLimiter limiter,
    ILogger<GroqChatModel> logger) : IChatModel
{
    private readonly ChatModelOptions _o = options.Value;

    public string ModelName => $"{_o.Provider}:{_o.Model}";

    public async Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatTurn> messages, ChatRequestOptions? options, CancellationToken ct)
    {
        var opts = options ?? new ChatRequestOptions();
        await limiter.Gate.WaitAsync(ct);
        try
        {
            using var response = await SendWithRetryAsync(() => BuildRequest(messages, opts, stream: false), HttpCompletionOption.ResponseContentRead, ct);
            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
            var content = json?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? string.Empty;
            var usage = json?["usage"];
            return new ChatCompletion(content, usage?["prompt_tokens"]?.GetValue<int>(), usage?["completion_tokens"]?.GetValue<int>(), ModelName);
        }
        finally
        {
            limiter.Gate.Release();
        }
    }

    public async IAsyncEnumerable<string> StreamAsync(IReadOnlyList<ChatTurn> messages, ChatRequestOptions? options,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var opts = options ?? new ChatRequestOptions();
        await limiter.Gate.WaitAsync(ct);
        try
        {
            using var response = await SendWithRetryAsync(() => BuildRequest(messages, opts, stream: true), HttpCompletionOption.ResponseHeadersRead, ct);
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(body, Encoding.UTF8);
            while (true)
            {
                string? line;
                try { line = await reader.ReadLineAsync(ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { throw new AiProviderException("ai_stream_interrupted", "The AI response stream was interrupted.", true, ex); }
                if (line is null) yield break;
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var data = line[5..].Trim();
                if (data == "[DONE]") yield break;

                string? delta = null;
                try
                {
                    var node = JsonNode.Parse(data);
                    if (node?["error"] is { } err)
                        throw new AiProviderException("ai_stream_error", err["message"]?.GetValue<string>() ?? "Model stream error.", true);
                    delta = node?["choices"]?[0]?["delta"]?["content"]?.GetValue<string>();
                }
                catch (JsonException) { /* keep-alive or partial line */ }
                if (!string.IsNullOrEmpty(delta)) yield return delta;
            }
        }
        finally
        {
            limiter.Gate.Release();
        }
    }

    private HttpRequestMessage BuildRequest(IReadOnlyList<ChatTurn> messages, ChatRequestOptions opts, bool stream)
    {
        var apiKey = ResolveApiKey();
        var payload = new JsonObject
        {
            ["model"] = _o.Model,
            ["messages"] = new JsonArray(messages.Select(m => (JsonNode)new JsonObject { ["role"] = m.Role, ["content"] = m.Content }).ToArray()),
            ["temperature"] = opts.Temperature,
            ["max_tokens"] = Math.Min(opts.MaxOutputTokens, _o.MaxOutputTokens),
            ["stream"] = stream
        };
        if (opts.JsonMode) payload["response_format"] = new JsonObject { ["type"] = "json_object" };

        var request = new HttpRequestMessage(HttpMethod.Post, $"{_o.BaseUrl.TrimEnd('/')}/chat/completions")
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        if (stream) request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        return request;
    }

    private string ResolveApiKey()
    {
        var key = !string.IsNullOrWhiteSpace(_o.ApiKey) ? _o.ApiKey : Environment.GetEnvironmentVariable("GROQ_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
            throw new AiProviderException("ai_not_configured",
                "The chat model API key is not configured. Set Ai:Chat:ApiKey (user-secrets) or GROQ_API_KEY.", false);
        return key;
    }

    private async Task<HttpResponseMessage> SendWithRetryAsync(Func<HttpRequestMessage> factory, HttpCompletionOption completion, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, _o.TimeoutSeconds)));
            HttpResponseMessage? response = null;
            try
            {
                using var request = factory();
                response = await http.SendAsync(request, completion, timeout.Token);
                if (response.IsSuccessStatusCode) return response;

                var status = response.StatusCode;
                var retryable = status == HttpStatusCode.TooManyRequests || (int)status >= 500;
                if (!retryable || attempt >= _o.MaxRetries)
                {
                    var body = await SafeReadAsync(response, ct);
                    response.Dispose();
                    var mapped = Map(status, body);
                    throw new AiProviderException(mapped.Code, $"{mapped.Message} (HTTP {(int)status}: {body})", mapped.IsTransient);
                }
                var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));
                response.Dispose();
                logger.LogWarning("Chat model returned {Status}; retrying in {Delay}s", (int)status, delay.TotalSeconds);
                await Task.Delay(delay > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : delay, ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                response?.Dispose();
                if (attempt >= _o.MaxRetries) throw new AiProviderException("ai_timeout", "The AI model did not respond in time.", true);
            }
            catch (HttpRequestException ex)
            {
                response?.Dispose();
                if (attempt >= _o.MaxRetries) throw new AiProviderException("ai_unreachable", "The AI model endpoint is unreachable.", true, ex);
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt + 1)), ct);
            }
        }
    }

    private static async Task<string> SafeReadAsync(HttpResponseMessage r, CancellationToken ct)
    {
        try { var s = await r.Content.ReadAsStringAsync(ct); return s.Length > 500 ? s[..500] : s; }
        catch { return string.Empty; }
    }

    internal static AiProviderException Map(HttpStatusCode status, string body) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
            new AiProviderException("ai_auth", "The AI provider rejected the API key.", false),
        HttpStatusCode.NotFound =>
            new AiProviderException("ai_model_not_found", "The configured AI model was not found at the provider.", false),
        HttpStatusCode.BadRequest when body.Contains("context_length", StringComparison.OrdinalIgnoreCase) =>
            new AiProviderException("ai_context_too_long", "The request exceeded the model's context window.", false),
        HttpStatusCode.BadRequest =>
            new AiProviderException("ai_bad_request", "The AI provider rejected the request.", false),
        HttpStatusCode.TooManyRequests =>
            new AiProviderException("ai_rate_limited", "The AI provider rate limit was reached. Try again shortly.", true),
        _ => new AiProviderException("ai_unavailable", "The AI provider is temporarily unavailable.", true)
    };
}
