using Microsoft.AspNetCore.DataProtection.KeyManagement;
using System.Security.Claims;
using KnowledgeBase.Application.Abstractions.Agents;
using KnowledgeBase.Application.Abstractions.AI;
using KnowledgeBase.Application.Abstractions.Documents;
using KnowledgeBase.Application.Abstractions.Indexing;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Infrastructure.Agents;
using KnowledgeBase.Infrastructure.AI;
using KnowledgeBase.Infrastructure.Authorization;
using KnowledgeBase.Infrastructure.Documents;
using KnowledgeBase.Infrastructure.Identity;
using KnowledgeBase.Infrastructure.Operations;
using KnowledgeBase.Infrastructure.Rag;
using KnowledgeBase.Infrastructure.Worker;
using KnowledgeBase.Persistence;
using KnowledgeBase.Persistence.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Registers Identity, storage, document processing, AI, RAG, agents and hosted workers.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration, bool runWorkers = true)
    {
        // Options (validated on startup where it matters).
        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.Section));
        services.Configure<AuthOptions>(configuration.GetSection(AuthOptions.Section));
        services.Configure<SeedOptions>(configuration.GetSection(SeedOptions.Section));
        services.Configure<ClientOptions>(configuration.GetSection(ClientOptions.Section));
        services.Configure<StorageOptions>(configuration.GetSection(StorageOptions.Section));
        services.Configure<ChunkingOptions>(configuration.GetSection(ChunkingOptions.Section));
        services.Configure<ChatModelOptions>(configuration.GetSection(ChatModelOptions.Section));
        services.Configure<EmbeddingOptions>(configuration.GetSection(EmbeddingOptions.Section));
        services.Configure<AgentOptions>(configuration.GetSection(AgentOptions.Section));
        services.Configure<RetrievalOptions>(configuration.GetSection(RetrievalOptions.Section));
        services.Configure<JobOptions>(configuration.GetSection(JobOptions.Section));
        services.Configure<OutboxOptions>(configuration.GetSection(OutboxOptions.Section));
        services.Configure<UploadOptions>(configuration.GetSection(UploadOptions.Section));

        // Identity (credentials live here, never in Domain). Token providers need Data Protection.
        // Key ring persisted in SQL so tokens survive restarts and are shared by every instance (no cloud dependency).
        services.AddSingleton<SqlDataProtectionKeyRepository>();
        services.AddDataProtection().SetApplicationName("KnowledgeHubAI");
        services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(sp =>
            new ConfigureOptions<KeyManagementOptions>(o => o.XmlRepository = sp.GetRequiredService<SqlDataProtectionKeyRepository>()));
        services.AddIdentityCore<ApplicationUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.Password.RequiredLength = 10;
                o.Password.RequireDigit = true;
                o.Password.RequireLowercase = true;
                o.Password.RequireUppercase = true;
                o.Password.RequireNonAlphanumeric = true;
                o.Password.RequiredUniqueChars = 4;
                o.Lockout.AllowedForNewUsers = true;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                o.SignIn.RequireConfirmedEmail = false; // enforced by IdentityService per Auth options
            })
            .AddRoles<ApplicationRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders();
        services.AddScoped<TokenService>();
        services.AddScoped<IdentityService>();
        services.AddScoped<IIdentityService>(sp => sp.GetRequiredService<IdentityService>());
        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<IUserAdministration, UserAdministration>();
        services.AddScoped<IProjectAccess, ProjectAccessService>();

        // Operations.
        services.AddScoped<IAuditWriter, SqlAuditWriter>(); // scoped: reads the per-request correlation id
        services.AddSingleton<LocalFileStore>();
        services.AddSingleton<IFileStore>(sp => sp.GetRequiredService<LocalFileStore>());
        services.AddSingleton<IFileStoreMaintenance, LocalFileStoreMaintenance>();
        services.Configure<EmailOptions>(configuration.GetSection("Email"));
        if (string.Equals(configuration["Email:Provider"], "Smtp", StringComparison.OrdinalIgnoreCase))
            services.AddSingleton<IEmailSender, SmtpEmailSender>();
        else
            services.AddSingleton<IEmailSender, DevEmailSender>();

        // Documents.
        services.AddSingleton<IDocumentExtractor, DocumentExtractor>();
        services.AddSingleton<IChunker, HeadingAwareChunker>();
        services.AddSingleton<IArtifactExporter, ArtifactExporter>();

        // AI providers.
        services.AddSingleton<ChatConcurrencyLimiter>();
        services.AddHttpClient<IChatModel, GroqChatModel>(c => c.Timeout = Timeout.InfiniteTimeSpan);
        services.AddHttpClient("embeddings", c => c.Timeout = Timeout.InfiniteTimeSpan);
        services.AddSingleton<IEmbeddingService, EmbeddingService>();

        // RAG.
        services.AddSingleton<EmbeddingProfileProvider>();
        services.AddSingleton<IVectorIndex, SqlVectorIndex>();
        services.AddScoped<IKnowledgeRetriever, KnowledgeRetriever>();
        services.AddScoped<IIngestionPipeline, IngestionPipeline>();

        // Agents.
        services.AddSingleton<IPromptRegistry, PromptRegistry>();
        services.AddScoped<AgentRunner>();
        services.AddScoped<EvidenceTools>();
        services.AddScoped<ArtifactWriter>();
        services.AddScoped<IAgentWorkflow, DocumentationWorkflow>();
        services.AddScoped<IAgentWorkflow, KtSummaryWorkflow>();
        services.AddScoped<IAgentWorkflow, OnboardingWorkflow>();
        services.AddScoped<IAgentWorkflow, AssessmentWorkflow>();
        services.AddScoped<IAgentWorkflow, GapAnalysisWorkflow>();
        services.AddScoped<IWorkflowExecutor, WorkflowExecutor>();

        services.AddScoped<InfrastructureInitializer>();
        services.AddScoped<Seeding.DemoDataSeeder>();

        if (runWorkers)
        {
            services.AddHostedService<JobProcessorService>();
            services.AddHostedService<OutboxDispatcherService>();
            services.AddHostedService<MaintenanceService>();
        }
        return services;
    }
}

/// <summary>Startup: schema + SQL objects, roles/permissions, admin account, prompts and active embedding profile.</summary>
public sealed class InfrastructureInitializer(
    DatabaseInitializer database,
    ApplicationDbContext db,
    UserManager<ApplicationUser> users,
    RoleManager<ApplicationRole> roles,
    IEmbeddingService embeddings,
    IChunker chunker,
    EmbeddingProfileProvider profiles,
    IOptions<SeedOptions> seed,
    IOptions<JobOptions> jobOptions,
    Seeding.DemoDataSeeder demoData,
    Microsoft.Extensions.Hosting.IHostEnvironment environment,
    ILogger<InfrastructureInitializer> logger)
{
    private static readonly Dictionary<string, (string Description, string[] Permissions)> RoleSeed = new()
    {
        [SystemRoles.Admin] = ("System administrator: users, roles, audit and job operations.", SystemPermissions.All.ToArray()),
        [SystemRoles.Auditor] = ("Read-only access to audit logs.", [SystemPermissions.AuditRead]),
        [SystemRoles.Operator] = ("Monitor and retry background jobs.", [SystemPermissions.JobsOperate]),
        [SystemRoles.User] = ("Standard employee account.", [SystemPermissions.ProjectsCreate])
    };

    public async Task InitializeAsync(CancellationToken ct)
    {
        await database.InitializeAsync(ct);

        foreach (var (name, (description, permissions)) in RoleSeed)
        {
            if (await roles.FindByNameAsync(name) is not null) continue;
            var role = new ApplicationRole(name, description);
            await roles.CreateAsync(role);
            foreach (var p in permissions) await roles.AddClaimAsync(role, new Claim(SystemPermissions.ClaimType, p));
        }

        var s = seed.Value;
        var admin = await users.FindByEmailAsync(s.AdminEmail);
        if (admin is null)
        {
            if (string.IsNullOrWhiteSpace(s.AdminPassword) && Microsoft.Extensions.Hosting.HostEnvironmentEnvExtensions.IsProduction(environment))
                throw new InvalidOperationException("Seed:AdminPassword must be set (environment variable Seed__AdminPassword) before the first start in Production.");
            var password = string.IsNullOrWhiteSpace(s.AdminPassword) ? "Admin@12345!" : s.AdminPassword;
            admin = new ApplicationUser
            {
                Id = Guid.NewGuid(), UserName = s.AdminEmail, Email = s.AdminEmail, DisplayName = s.AdminFullName,
                EmailConfirmed = true, IsActive = true, CreatedUtc = DateTime.UtcNow, LockoutEnabled = true
            };
            var result = await users.CreateAsync(admin, password);
            if (!result.Succeeded)
                throw new InvalidOperationException("Admin seed failed: " + string.Join("; ", result.Errors.Select(e => e.Description)));
            await users.AddToRolesAsync(admin, [SystemRoles.Admin, SystemRoles.User]);
            if (string.IsNullOrWhiteSpace(s.AdminPassword))
                logger.LogWarning("Seeded admin {Email} with the default development password 'Admin@12345!'. Change it after first sign-in.", s.AdminEmail);
        }

        await PromptRegistry.SeedAsync(db, ct);

        var changed = await profiles.EnsureActiveAsync(embeddings.ModelName, embeddings.Dimensions, chunker.Version, ct);
        if (changed)
        {
            // Embedding model/chunker changed: re-index every published version under the new profile.
            var versions = await db.DocumentVersions.Where(v => v.IsPublished && !v.Document!.IsRevoked)
                .Select(v => new { v.Id, v.ProjectId, v.UploadedByUserId }).ToListAsync(ct);
            var now = DateTime.UtcNow;
            foreach (var v in versions)
                db.Jobs.Add(Domain.Entities.Operations.Job.ForDocument(v.ProjectId, v.UploadedByUserId, JobKind.Reindex, v.Id,
                    $"reindex:v{v.Id}:profile:{now:yyyyMMddHHmmss}", jobOptions.Value.MaxAttempts, now));
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Embedding profile changed to {Model}; queued {Count} re-index job(s).", embeddings.ModelName, versions.Count);
        }

        await demoData.SeedAsync(ct);
    }
}
