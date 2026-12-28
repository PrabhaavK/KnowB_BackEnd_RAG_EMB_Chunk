using KnowledgeBase.Application.Authentication;
using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Infrastructure.Authentication;
using KnowledgeBase.Infrastructure.Embeddings;
using KnowledgeBase.Infrastructure.Jobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;

namespace KnowledgeBase.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var jwtSection = configuration.GetSection("Jwt");
        var expirationMinutesValue = jwtSection["ExpirationMinutes"];
        var expirationMinutes = 60;

        if (expirationMinutesValue is not null
            && !int.TryParse(expirationMinutesValue, out expirationMinutes))
        {
            throw new InvalidOperationException(
                "JWT expiration must be a valid integer number of minutes.");
        }

        var jwtOptions = new JwtOptions(
            Issuer: jwtSection["Issuer"] ?? string.Empty,
            Audience: jwtSection["Audience"] ?? string.Empty,
            SigningKey: jwtSection["SigningKey"] ?? string.Empty,
            ExpirationMinutes: expirationMinutes);

        services.AddSingleton(jwtOptions);
        services.AddSingleton<IJwtTokenService, JwtTokenService>();
        if (Encoding.UTF8.GetByteCount(jwtOptions.SigningKey) < 32)
        {
            throw new InvalidOperationException(
                "JWT signing key must be at least 32 bytes long.");
        }

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwtOptions.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwtOptions.Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(
                        Encoding.UTF8.GetBytes(jwtOptions.SigningKey)),
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.Zero
                };
                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        var accessToken = context.Request.Query["access_token"];
                        if (!string.IsNullOrEmpty(accessToken)
                            && context.Request.Path.StartsWithSegments("/hubs/knowledge"))
                        {
                            context.Token = accessToken;
                        }

                        return Task.CompletedTask;
                    }
                };
            });
        services.AddAuthorization();

        services.AddOptions<EmbeddingOptions>()
            .Bind(configuration.GetSection(EmbeddingOptions.SectionName))
            .Validate(options => options.IsValid(), "Embedding provider configuration is invalid.")
            .ValidateOnStart();
        services.AddSingleton(provider =>
        {
            var options = provider
                .GetRequiredService<Microsoft.Extensions.Options.IOptions<EmbeddingOptions>>()
                .Value;
            options.Validate();
            return new SemaphoreSlim(options.MaxConcurrency);
        });
        services.AddHttpClient<IEmbeddingService, ApiEmbeddingService>();

        services.AddOptions<JobWorkerOptions>()
            .Bind(configuration.GetSection(JobWorkerOptions.SectionName))
            .Validate(options => options.IsValid(), "Job worker configuration is invalid.")
            .ValidateOnStart();
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<JobLeaseManager>();
        services.AddHostedService<JobWorkerService>();

        services.AddOptions<OutboxOptions>()
            .Bind(configuration.GetSection(OutboxOptions.SectionName))
            .Validate(options => options.IsValid(), "Outbox configuration is invalid.")
            .ValidateOnStart();
        services.AddHostedService<OutboxDispatcher>();

        return services;
    }
}
