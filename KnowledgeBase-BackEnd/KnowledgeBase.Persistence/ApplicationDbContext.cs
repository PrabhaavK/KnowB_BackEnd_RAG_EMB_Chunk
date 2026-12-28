using System.Text.Json;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Domain.Common;
using KnowledgeBase.Domain.Entities.Assessments;
using KnowledgeBase.Domain.Entities.Chat;
using KnowledgeBase.Domain.Entities.Documents;
using KnowledgeBase.Domain.Entities.KnowledgeTransfer;
using KnowledgeBase.Domain.Entities.Onboarding;
using KnowledgeBase.Domain.Entities.Operations;
using KnowledgeBase.Domain.Entities.Projects;
using KnowledgeBase.Domain.Entities.Workflows;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Persistence.Configurations;
using KnowledgeBase.Persistence.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace KnowledgeBase.Persistence;

/// <summary>
/// Single EF Core context (Identity + business schemas). SQL Server is the source of truth.
/// Domain events are written to ops.OutboxEvents in the same transaction as the state change.
/// </summary>
public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<ApplicationUser, ApplicationRole, Guid>(options), IApplicationDbContext
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<ProjectRole> ProjectRoles => Set<ProjectRole>();
    public DbSet<ProjectAccessRequest> ProjectAccessRequests => Set<ProjectAccessRequest>();
    public DbSet<UserPreference> UserPreferences => Set<UserPreference>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentVersion> DocumentVersions => Set<DocumentVersion>();
    public DbSet<DocumentChunk> DocumentChunks => Set<DocumentChunk>();
    public DbSet<EmbeddingProfile> EmbeddingProfiles => Set<EmbeddingProfile>();
    public DbSet<ChunkEmbedding> ChunkEmbeddings => Set<ChunkEmbedding>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<MessageCitation> MessageCitations => Set<MessageCitation>();
    public DbSet<KtSession> KtSessions => Set<KtSession>();
    public DbSet<SessionParticipant> SessionParticipants => Set<SessionParticipant>();
    public DbSet<Transcript> Transcripts => Set<Transcript>();
    public DbSet<GeneratedArtifact> GeneratedArtifacts => Set<GeneratedArtifact>();
    public DbSet<WorkflowRun> WorkflowRuns => Set<WorkflowRun>();
    public DbSet<PromptVersion> PromptVersions => Set<PromptVersion>();
    public DbSet<AgentExecution> AgentExecutions => Set<AgentExecution>();
    public DbSet<KnowledgeGap> KnowledgeGaps => Set<KnowledgeGap>();
    public DbSet<OnboardingPlan> OnboardingPlans => Set<OnboardingPlan>();
    public DbSet<OnboardingTask> OnboardingTasks => Set<OnboardingTask>();
    public DbSet<Assessment> Assessments => Set<Assessment>();
    public DbSet<Question> Questions => Set<Question>();
    public DbSet<QuestionOption> QuestionOptions => Set<QuestionOption>();
    public DbSet<Attempt> Attempts => Set<Attempt>();
    public DbSet<AttemptAnswer> AttemptAnswers => Set<AttemptAnswer>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<OutboxEvent> OutboxEvents => Set<OutboxEvent>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // Identity tables → auth schema.
        builder.Entity<ApplicationUser>(e =>
        {
            e.ToTable("Users", "auth");
            e.Property(u => u.DisplayName).HasMaxLength(150).IsRequired();
            e.Property(u => u.IsActive).HasDefaultValue(false);
            e.Property(u => u.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
            e.HasIndex(u => u.NormalizedEmail).HasDatabaseName("UX_Users_NormalizedEmail").IsUnique().HasFilter("[NormalizedEmail] IS NOT NULL");
        });
        builder.Entity<ApplicationRole>(e =>
        {
            e.ToTable("Roles", "auth");
            e.Property(r => r.Description).HasMaxLength(300);
        });
        builder.Entity<IdentityUserRole<Guid>>().ToTable("UserRoles", "auth");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("UserClaims", "auth");
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("RoleClaims", "auth");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("UserLogins", "auth");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("UserTokens", "auth");
        builder.Entity<RefreshToken>(e =>
        {
            e.ToTable("RefreshTokens", "auth");
            e.HasKey(t => t.Id);
            e.Property(t => t.TokenHash).HasMaxLength(32).IsFixedLength();
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasIndex(t => new { t.UserId, t.FamilyId });
            e.HasOne<ApplicationUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<RefreshToken>().WithMany().HasForeignKey(t => t.ReplacedById).OnDelete(DeleteBehavior.NoAction);
            e.Property(t => t.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        });

        builder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);

        foreach (var entityType in builder.Model.GetEntityTypes().ToList())
        {
            var clr = entityType.ClrType;
            if (typeof(IHasDomainEvents).IsAssignableFrom(clr))
                builder.Entity(clr).Ignore(nameof(IHasDomainEvents.DomainEvents));
        }
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder c)
    {
        // datetime2(3) everywhere, always read back as UTC.
        c.Properties<DateTime>().HavePrecision(3).HaveConversion<UtcDateTimeConverter>();
        c.Properties<DateTime?>().HavePrecision(3).HaveConversion<NullableUtcDateTimeConverter>();

        // Stable status strings, never ordinal values.
        c.Properties<ProjectStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<AccessRequestStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<DocumentStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<EmbeddingStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<MessageRole>().HaveConversion<string>().HaveMaxLength(16);
        c.Properties<MessageStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<KtSessionStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<AttendanceStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<ReviewStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<ArtifactKind>().HaveConversion<string>().HaveMaxLength(40);
        c.Properties<PlanStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<AssessmentStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<AttemptStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<WorkflowStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<WorkflowKind>().HaveConversion<string>().HaveMaxLength(40);
        c.Properties<AgentStepStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<GapSeverity>().HaveConversion<string>().HaveMaxLength(12);
        c.Properties<GapStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<JobKind>().HaveConversion<string>().HaveMaxLength(40);
        c.Properties<JobStatus>().HaveConversion<string>().HaveMaxLength(20);
        c.Properties<AuditOutcome>().HaveConversion<string>().HaveMaxLength(20);
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var aggregates = ChangeTracker.Entries().Select(e => e.Entity).OfType<IHasDomainEvents>()
            .Where(a => a.DomainEvents.Count > 0).ToList();
        if (aggregates.Count == 0) return await base.SaveChangesAsync(cancellationToken);

        var events = aggregates.SelectMany(a => a.DomainEvents).ToList();
        aggregates.ForEach(a => a.ClearDomainEvents());

        var ownTransaction = Database.CurrentTransaction is null ? await Database.BeginTransactionAsync(cancellationToken) : null;
        try
        {
            var written = await base.SaveChangesAsync(cancellationToken);
            // Payloads are evaluated after the first save so identity values are populated.
            foreach (var e in events)
                OutboxEvents.Add(OutboxEvent.Create(e.ProjectId, e.GetType().Name, JsonSerializer.Serialize(e.ToPayload()), e.OccurredUtc));
            written += await base.SaveChangesAsync(cancellationToken);
            if (ownTransaction is not null) await ownTransaction.CommitAsync(cancellationToken);
            return written;
        }
        finally
        {
            if (ownTransaction is not null) await ownTransaction.DisposeAsync();
        }
    }

    public async Task<IAppTransaction> BeginTransactionAsync(CancellationToken ct = default)
    {
        if (Database.CurrentTransaction is not null) return NoopTransaction.Instance;
        return new EfTransaction(await Database.BeginTransactionAsync(ct));
    }

    private sealed class EfTransaction(IDbContextTransaction tx) : IAppTransaction
    {
        public Task CommitAsync(CancellationToken ct = default) => tx.CommitAsync(ct);
        public Task RollbackAsync(CancellationToken ct = default) => tx.RollbackAsync(ct);
        public ValueTask DisposeAsync() => tx.DisposeAsync();
    }

    private sealed class NoopTransaction : IAppTransaction
    {
        public static readonly NoopTransaction Instance = new();
        public Task CommitAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task RollbackAsync(CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
