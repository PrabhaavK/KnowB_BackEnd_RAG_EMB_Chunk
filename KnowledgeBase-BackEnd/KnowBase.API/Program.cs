using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Asp.Versioning;
using KnowBase.API.Health;
using KnowBase.API.Hubs;
using KnowBase.API.Middleware;
using KnowBase.API.OpenApi;
using KnowBase.API.Security;
using KnowledgeBase.Application;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Infrastructure;
using KnowledgeBase.Infrastructure.Identity;
using KnowledgeBase.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, services, lc) => lc
    .ReadFrom.Configuration(ctx.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File(Path.Combine(ctx.HostingEnvironment.ContentRootPath, "logs", "knowledgebase-.log"),
        rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14));

// Graceful shutdown: give background workers time to release job leases.
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30));
builder.WebHost.ConfigureKestrel(o =>
{
    o.AddServerHeader = false;
    o.Limits.MaxRequestBodySize = 32L * 1024 * 1024;
});

// ───────────── Composition root ─────────────
builder.Services.AddApplication();
builder.Services.AddPersistence(builder.Configuration);
builder.Services.AddInfrastructure(builder.Configuration, runWorkers: builder.Configuration.GetValue("Jobs:RunInApi", true));

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();
builder.Services.AddSingleton<IRealtimeNotifier, HubRealtimeNotifier>();
builder.Services.AddMemoryCache();

builder.Services.AddControllers()
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    })
    .ConfigureApiBehaviorOptions(o =>
    {
        // Same problem shape as domain validation errors: { code: "validation_failed", errors: { field: [..] } }.
        o.InvalidModelStateResponseFactory = ctx =>
        {
            var errors = ctx.ModelState.Where(e => e.Value?.Errors.Count > 0)
                .ToDictionary(e => string.IsNullOrEmpty(e.Key) ? "request" : char.ToLowerInvariant(e.Key[0]) + e.Key[1..],
                    e => e.Value!.Errors.Select(x => string.IsNullOrWhiteSpace(x.ErrorMessage) ? "Invalid value." : x.ErrorMessage).ToArray());
            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "One or more validation errors occurred.",
                Type = "https://httpstatuses.io/400",
                Instance = ctx.HttpContext.Request.Path
            };
            problem.Extensions["code"] = "validation_failed";
            problem.Extensions["correlationId"] = ctx.HttpContext.Response.Headers[CorrelationIdMiddleware.Header].ToString();
            problem.Extensions["errors"] = errors;
            return new BadRequestObjectResult(problem) { ContentTypes = { "application/problem+json" } };
        };
    });
builder.Services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = 30L * 1024 * 1024);

// ───────────── API versioning + OpenAPI (one document per version) ─────────────
// URL segment versioning keeps existing /api/v1/... URLs. To add v2: annotate controllers with [ApiVersion("2.0")]
// (or [MapToApiVersion]) and add "v2" to ApiDocs.Versions; Swagger UI then shows a version selector.
builder.Services.AddApiVersioning(o =>
    {
        o.DefaultApiVersion = new ApiVersion(1, 0);
        o.AssumeDefaultVersionWhenUnspecified = true;
        o.ReportApiVersions = true; // api-supported-versions / api-deprecated-versions response headers
        o.ApiVersionReader = new UrlSegmentApiVersionReader();
    })
    .AddMvc()
    .AddApiExplorer(o =>
    {
        o.GroupNameFormat = "'v'VVV";
        o.SubstituteApiVersionInUrl = true;
    });
foreach (var version in ApiDocs.Versions)
    builder.Services.AddOpenApi(version, o =>
    {
        o.AddDocumentTransformer<BearerSecuritySchemeTransformer>();
        o.AddOperationTransformer<AuthorizeOperationTransformer>();
    });

// ───────────── Authentication (JWT in memory on the client, refresh in HttpOnly cookie) ─────────────
var jwt = builder.Configuration.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();
var signingKey = TokenService.CreateKey(jwt.SigningKey); // fails fast when the key is missing or too short
if (!builder.Environment.IsDevelopment() && jwt.SigningKey.StartsWith("DEV-ONLY", StringComparison.Ordinal))
    throw new InvalidOperationException("The development JWT signing key must not be used outside Development. Set Jwt__SigningKey.");
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = signingKey,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "name",
            RoleClaimType = "role"
        };
        o.Events = new JwtBearerEvents
        {
            // SignalR sends the token in the query string for WebSockets/SSE.
            OnMessageReceived = ctx =>
            {
                var token = ctx.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments(KnowledgeHub.Path))
                    ctx.Token = token;
                return Task.CompletedTask;
            },
            // One identity everywhere: deactivation, password change or role change (security stamp rotation)
            // invalidates existing access tokens on every server within the cache window, not only at expiry.
            OnTokenValidated = async ctx =>
            {
                if (!Guid.TryParse(ctx.Principal?.FindFirst("sub")?.Value, out var userId)) { ctx.Fail("invalid_subject"); return; }
                var cache = ctx.HttpContext.RequestServices.GetRequiredService<IMemoryCache>();
                var state = await cache.GetOrCreateAsync($"user-auth:{userId}", async entry =>
                {
                    entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30);
                    var db = ctx.HttpContext.RequestServices.GetRequiredService<ApplicationDbContext>();
                    var row = await db.Users.AsNoTracking().Where(u => u.Id == userId)
                        .Select(u => new { u.IsActive, u.SecurityStamp }).FirstOrDefaultAsync();
                    return row is null ? null : new UserAuthState(row.IsActive, TokenService.StampFingerprint(row.SecurityStamp));
                });
                if (state is not { IsActive: true }) { ctx.Fail("account_inactive"); return; }
                var stamp = ctx.Principal?.FindFirst(TokenService.StampClaim)?.Value;
                if (stamp != state.StampFingerprint) ctx.Fail("session_revoked");
            }
        };
    });
builder.Services.AddAuthorization();

// ───────────── Rate limits ─────────────
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = async (ctx, ct) =>
    {
        if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry))
            ctx.HttpContext.Response.Headers.RetryAfter = ((int)retry.TotalSeconds).ToString();
        var problem = new ProblemDetails { Status = 429, Title = "Too many requests. Try again shortly.", Type = "https://httpstatuses.io/429" };
        problem.Extensions["code"] = "rate_limited";
        await ctx.HttpContext.Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json", ct);
    };
    o.AddPolicy(Policies.AuthRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy(Policies.ChatRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirst("sub")?.Value ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anon",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy(Policies.UploadRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirst("sub")?.Value ?? "anon",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(5) }));
});

// ───────────── CORS (only needed when the SPA is not served from the same origin / dev proxy) ─────────────
var clientOrigins = (builder.Configuration["Client:BaseUrl"] ?? "http://localhost:5173")
    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(clientOrigins).AllowAnyHeader().AllowAnyMethod().AllowCredentials()
    .WithExposedHeaders(CorrelationIdMiddleware.Header, "Content-Disposition", "api-supported-versions")));

// ───────────── Reverse proxy (IIS, Nginx, a load balancer): trust X-Forwarded-* only from configured proxies ─────────────
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    foreach (var ip in builder.Configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [])
        if (System.Net.IPAddress.TryParse(ip, out var address)) o.KnownProxies.Add(address);
});

// ───────────── Health (liveness vs dependency readiness) ─────────────
builder.Services.AddHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"])
    .AddCheck<SqlHealthCheck>("sql", tags: ["ready"])
    .AddCheck<AiConfigurationHealthCheck>("ai", tags: ["ready"]);

var app = builder.Build();

// ───────────── Database, seed data, prompts, embedding profile ─────────────
using (var scope = app.Services.CreateScope())
{
    var initializer = scope.ServiceProvider.GetRequiredService<InfrastructureInitializer>();
    await initializer.InitializeAsync(CancellationToken.None);
}

if (app.Configuration.GetValue("ReverseProxy:Enabled", false)) app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<ExceptionMiddleware>();
app.UseSerilogRequestLogging(o => o.GetLevel = (http, _, ex) =>
    ex is not null || http.Response.StatusCode >= 500 ? Serilog.Events.LogEventLevel.Error : Serilog.Events.LogEventLevel.Information);

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    if (app.Configuration.GetValue("Https:Redirect", true)) app.UseHttpsRedirection();
}

var swaggerEnabled = app.Configuration.GetValue("Swagger:Enabled", app.Environment.IsDevelopment());
app.Use(async (ctx, next) =>
{
    var headers = ctx.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    headers["X-Frame-Options"] = "SAMEORIGIN"; // the SPA previews source PDFs in a same-origin frame
    headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    // The API serves JSON only; Swagger UI needs scripts and styles from its own origin.
    if (!ctx.Request.Path.StartsWithSegments("/swagger"))
        headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'self'";
    await next();
});

app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

if (swaggerEnabled)
{
    app.MapOpenApi(); // /openapi/v1.json (one document per API version)
    app.UseSwaggerUI(o => // /swagger
    {
        foreach (var version in Enumerable.Reverse(ApiDocs.Versions))
            o.SwaggerEndpoint($"/openapi/{version}.json", $"KnowledgeHub AI {version}");
        o.DocumentTitle = "KnowledgeHub AI API";
        o.EnablePersistAuthorization();
        o.EnableTryItOutByDefault();
        o.DisplayRequestDuration();
        o.EnableFilter();
        o.OAuthAppName("KnowledgeHub AI Swagger");
        o.OAuthClientId("swagger-ui");
    });
}

app.MapControllers();
app.MapHub<KnowledgeHub>(KnowledgeHub.Path);
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = c => c.Tags.Contains("live") });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });

app.Run();

/// <summary>Published OpenAPI documents; add "v2" here when a second API version exists.</summary>
internal static class ApiDocs
{
    public static readonly string[] Versions = ["v1"];
}

internal sealed record UserAuthState(bool IsActive, string StampFingerprint);

public partial class Program;
