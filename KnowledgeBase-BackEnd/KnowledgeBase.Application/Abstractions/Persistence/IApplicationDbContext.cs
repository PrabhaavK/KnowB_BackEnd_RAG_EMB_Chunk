using KnowledgeBase.Domain.Entities.Assessments;
using KnowledgeBase.Domain.Entities.Chat;
using KnowledgeBase.Domain.Entities.Documents;
using KnowledgeBase.Domain.Entities.KnowledgeTransfer;
using KnowledgeBase.Domain.Entities.Onboarding;
using KnowledgeBase.Domain.Entities.Operations;
using KnowledgeBase.Domain.Entities.Projects;
using KnowledgeBase.Domain.Entities.Workflows;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Application.Abstractions.Persistence;

/// <summary>
/// Unit of work over the SQL source of truth. Handlers write through aggregates and commit with
/// <see cref="SaveChangesAsync"/>. Domain events are converted to outbox rows inside the same transaction.
/// </summary>
public interface IApplicationDbContext
{
    DbSet<Project> Projects { get; }
    DbSet<ProjectMember> ProjectMembers { get; }
    DbSet<ProjectAccessRequest> ProjectAccessRequests { get; }
    DbSet<ProjectRole> ProjectRoles { get; }
    DbSet<UserPreference> UserPreferences { get; }

    DbSet<Document> Documents { get; }
    DbSet<DocumentVersion> DocumentVersions { get; }
    DbSet<DocumentChunk> DocumentChunks { get; }
    DbSet<EmbeddingProfile> EmbeddingProfiles { get; }
    DbSet<ChunkEmbedding> ChunkEmbeddings { get; }

    DbSet<Conversation> Conversations { get; }
    DbSet<Message> Messages { get; }
    DbSet<MessageCitation> MessageCitations { get; }

    DbSet<KtSession> KtSessions { get; }
    DbSet<SessionParticipant> SessionParticipants { get; }
    DbSet<Transcript> Transcripts { get; }

    DbSet<GeneratedArtifact> GeneratedArtifacts { get; }
    DbSet<WorkflowRun> WorkflowRuns { get; }
    DbSet<PromptVersion> PromptVersions { get; }
    DbSet<AgentExecution> AgentExecutions { get; }
    DbSet<KnowledgeGap> KnowledgeGaps { get; }

    DbSet<OnboardingPlan> OnboardingPlans { get; }
    DbSet<OnboardingTask> OnboardingTasks { get; }
    DbSet<Assessment> Assessments { get; }
    DbSet<Question> Questions { get; }
    DbSet<QuestionOption> QuestionOptions { get; }
    DbSet<Attempt> Attempts { get; }
    DbSet<AttemptAnswer> AttemptAnswers { get; }

    DbSet<Job> Jobs { get; }
    DbSet<OutboxEvent> OutboxEvents { get; }
    DbSet<AuditLog> AuditLogs { get; }

    Task<int> SaveChangesAsync(CancellationToken ct = default);

    /// <summary>Explicit short transaction for multi-step writes.</summary>
    Task<IAppTransaction> BeginTransactionAsync(CancellationToken ct = default);
}

public interface IAppTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken ct = default);
    Task RollbackAsync(CancellationToken ct = default);
}
