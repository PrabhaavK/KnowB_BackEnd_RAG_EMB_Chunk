using KnowledgeBase.Application.Abstractions.AI;
using KnowledgeBase.Infrastructure.AI;
using KnowledgeBase.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace KnowBase.API.Health;

public sealed class SqlHealthCheck(IDbContextFactory<ApplicationDbContext> factory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            return await db.Database.CanConnectAsync(ct) ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("database unreachable");
        }
        catch (Exception) { return HealthCheckResult.Unhealthy("database unreachable"); }
    }
}

/// <summary>Reports configuration readiness only (no paid API call on every probe). Minimal public detail.</summary>
public sealed class AiConfigurationHealthCheck(IOptions<ChatModelOptions> chat, IEmbeddingService embeddings) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        var chatKey = !string.IsNullOrWhiteSpace(chat.Value.ApiKey) || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GROQ_API_KEY"));
        var data = new Dictionary<string, object> { ["chatModel"] = chat.Value.Model, ["embeddings"] = embeddings.ModelName };
        if (!chatKey) return Task.FromResult(HealthCheckResult.Degraded("chat model API key not configured", data: data));
        return Task.FromResult(embeddings.ModelName.StartsWith("Local:")
            ? HealthCheckResult.Degraded("using offline Local embeddings", data: data)
            : HealthCheckResult.Healthy(data: data));
    }
}
