using KnowledgeBase.Domain.Entities.Assessments;
using KnowledgeBase.Domain.Entities.Documents;
using KnowledgeBase.Domain.Entities.Onboarding;
using KnowledgeBase.Domain.Entities.Operations;
using KnowledgeBase.Domain.Entities.Projects;
using KnowledgeBase.Domain.Entities.Workflows;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Persistence.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KnowledgeBase.Persistence.Configurations;

// ───────────── ai ─────────────

internal sealed class WorkflowRunConfiguration : IEntityTypeConfiguration<WorkflowRun>
{
    public void Configure(EntityTypeBuilder<WorkflowRun> b)
    {
        b.ToTable("WorkflowRuns", "ai", t =>
        {
            t.HasCheckConstraint("CK_Runs_Input", "ISJSON([InputJson]) = 1");
            t.HasCheckConstraint("CK_Runs_Result", "[ResultJson] IS NULL OR ISJSON([ResultJson]) = 1");
        });
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.ProjectId, x.Id }).HasName("UQ_Runs_Project_Id");
        b.HasIndex(x => x.CorrelationId).IsUnique();
        b.HasIndex(x => new { x.ProjectId, x.Status, x.CreatedUtc });
        b.Property(x => x.InputJson).IsRequired();
        b.Property(x => x.ErrorCode).HasMaxLength(80);
        b.Property(x => x.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.Property(x => x.RowVersion).IsRowVersion().HasColumnName("Version");
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RequestedByUserId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class PromptVersionConfiguration : IEntityTypeConfiguration<PromptVersion>
{
    public void Configure(EntityTypeBuilder<PromptVersion> b)
    {
        b.ToTable("PromptVersions", "ai", t => t.HasCheckConstraint("CK_Prompts_Revision", "[RevisionNo] > 0"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.Property(x => x.Template).IsRequired();
        b.Property(x => x.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.HasIndex(x => new { x.Name, x.RevisionNo }).IsUnique();
        b.HasIndex(x => x.Name).IsUnique().HasFilter("[IsActive] = 1").HasDatabaseName("UX_Prompts_ActiveName");
    }
}

internal sealed class AgentExecutionConfiguration : IEntityTypeConfiguration<AgentExecution>
{
    public void Configure(EntityTypeBuilder<AgentExecution> b)
    {
        b.ToTable("AgentExecutions", "ai", t =>
        {
            t.HasCheckConstraint("CK_Exec_Step", "[StepNo] > 0 AND [AttemptNo] > 0");
            t.HasCheckConstraint("CK_Exec_Tokens", "([InputTokens] IS NULL OR [InputTokens] >= 0) AND ([OutputTokens] IS NULL OR [OutputTokens] >= 0)");
        });
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.WorkflowRunId, x.StepNo, x.AttemptNo }).IsUnique();
        b.Property(x => x.AgentName).HasMaxLength(100).IsRequired();
        b.Property(x => x.ModelName).HasMaxLength(150).IsRequired();
        b.Property(x => x.ErrorCode).HasMaxLength(80);
        b.Property(x => x.StartedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.HasOne<WorkflowRun>().WithMany()
            .HasForeignKey(x => new { x.ProjectId, x.WorkflowRunId })
            .HasPrincipalKey(r => new { r.ProjectId, r.Id })
            .OnDelete(DeleteBehavior.NoAction);
        b.HasOne<PromptVersion>().WithMany().HasForeignKey(x => x.PromptVersionId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class GeneratedArtifactConfiguration : IEntityTypeConfiguration<GeneratedArtifact>
{
    public void Configure(EntityTypeBuilder<GeneratedArtifact> b)
    {
        b.ToTable("GeneratedArtifacts", "ai", t => t.HasCheckConstraint("CK_Artifacts_Revision", "[RevisionNo] > 0"));
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.ProjectId, x.Id }).HasName("UQ_Artifacts_Project_Id");
        b.HasIndex(x => new { x.WorkflowRunId, x.RevisionNo }).IsUnique();
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.Status).HasDefaultValue(ReviewStatus.Draft).HasSentinel(ReviewStatus.Draft);
        b.Property(x => x.ReviewComment).HasMaxLength(2000);
        b.HasOne<WorkflowRun>().WithMany()
            .HasForeignKey(x => new { x.ProjectId, x.WorkflowRunId })
            .HasPrincipalKey(r => new { r.ProjectId, r.Id })
            .OnDelete(DeleteBehavior.NoAction);
        b.HasOne<DocumentVersion>().WithMany()
            .HasForeignKey(x => new { x.ProjectId, x.DocumentVersionId })
            .HasPrincipalKey(v => new { v.ProjectId, v.Id })
            .OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ReviewedByUserId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class KnowledgeGapConfiguration : IEntityTypeConfiguration<KnowledgeGap>
{
    public void Configure(EntityTypeBuilder<KnowledgeGap> b)
    {
        b.ToTable("KnowledgeGaps", "ai");
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.ProjectId, x.Id }).HasName("UQ_Gaps_Project_Id");
        b.Property(x => x.Topic).HasMaxLength(200).IsRequired();
        b.Property(x => x.Description).HasMaxLength(2000).IsRequired();
        b.Property(x => x.Status).HasDefaultValue(GapStatus.Open).HasSentinel(GapStatus.Open);
        b.Property(x => x.ResolutionNote).HasMaxLength(2000);
        b.Property(x => x.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.Property(x => x.RowVersion).IsRowVersion().HasColumnName("Version");
        b.HasIndex(x => new { x.ProjectId, x.Status, x.Severity });
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<WorkflowRun>().WithMany().HasForeignKey(x => x.WorkflowRunId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AssignedUserId).OnDelete(DeleteBehavior.NoAction);
    }
}

// ───────────── learn ─────────────

internal sealed class OnboardingPlanConfiguration : IEntityTypeConfiguration<OnboardingPlan>
{
    public void Configure(EntityTypeBuilder<OnboardingPlan> b)
    {
        b.ToTable("OnboardingPlans", "learn");
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.ProjectId, x.Id }).HasName("UQ_Plans_Project_Id");
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.Status).HasDefaultValue(PlanStatus.Draft).HasSentinel(PlanStatus.Draft);
        b.Property(x => x.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.Property(x => x.RowVersion).IsRowVersion().HasColumnName("Version");
        b.HasIndex(x => new { x.AssignedUserId, x.Status });
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AssignedUserId).OnDelete(DeleteBehavior.NoAction);
        b.HasMany(x => x.Tasks).WithOne()
            .HasForeignKey(t => new { t.ProjectId, t.PlanId })
            .HasPrincipalKey(p => new { p.ProjectId, p.Id })
            .OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Tasks).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class OnboardingTaskConfiguration : IEntityTypeConfiguration<OnboardingTask>
{
    public void Configure(EntityTypeBuilder<OnboardingTask> b)
    {
        b.ToTable("OnboardingTasks", "learn", t => t.HasCheckConstraint("CK_Tasks_Ordinal", "[Ordinal] > 0"));
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.ProjectId, x.Id }).HasName("UQ_Tasks_Project_Id");
        b.HasIndex(x => new { x.PlanId, x.Ordinal }).IsUnique();
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.Instructions).IsRequired();
        b.HasOne<DocumentVersion>().WithMany().HasForeignKey(x => x.SourceVersionId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class AssessmentConfiguration : IEntityTypeConfiguration<Assessment>
{
    public void Configure(EntityTypeBuilder<Assessment> b)
    {
        b.ToTable("Assessments", "learn", t =>
        {
            t.HasCheckConstraint("CK_Assessments_Pass", "[PassPercent] BETWEEN 0 AND 100");
            t.HasCheckConstraint("CK_Assessments_Revision", "[RevisionNo] > 0");
        });
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.ProjectId, x.Id }).HasName("UQ_Assessments_Project_Id");
        b.Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Property(x => x.Status).HasDefaultValue(AssessmentStatus.Draft).HasSentinel(AssessmentStatus.Draft);
        b.Property(x => x.PassPercent).HasPrecision(5, 2);
        b.Property(x => x.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.Property(x => x.RowVersion).IsRowVersion().HasColumnName("Version");
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Assessment>().WithMany().HasForeignKey(x => x.PreviousAssessmentId).OnDelete(DeleteBehavior.NoAction);
        b.HasMany(x => x.Questions).WithOne()
            .HasForeignKey(q => new { q.ProjectId, q.AssessmentId })
            .HasPrincipalKey(a => new { a.ProjectId, a.Id })
            .OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Questions).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class QuestionConfiguration : IEntityTypeConfiguration<Question>
{
    public void Configure(EntityTypeBuilder<Question> b)
    {
        b.ToTable("Questions", "learn", t =>
        {
            t.HasCheckConstraint("CK_Questions_Ordinal", "[Ordinal] > 0");
            t.HasCheckConstraint("CK_Questions_Points", "[MaxPoints] > 0");
        });
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.ProjectId, x.Id }).HasName("UQ_Questions_Project_Id");
        b.HasIndex(x => new { x.AssessmentId, x.Ordinal }).IsUnique();
        b.Property(x => x.Prompt).IsRequired();
        b.Property(x => x.MaxPoints).HasPrecision(8, 2);
        b.Property(x => x.Explanation).HasMaxLength(2000);
        // Optional evidence link; project scope is validated by the handler before assignment.
        b.HasOne<DocumentChunk>().WithMany().HasForeignKey(x => x.SourceChunkId).OnDelete(DeleteBehavior.NoAction);
        b.HasMany(x => x.Options).WithOne().HasForeignKey(o => o.QuestionId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Options).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class QuestionOptionConfiguration : IEntityTypeConfiguration<QuestionOption>
{
    public void Configure(EntityTypeBuilder<QuestionOption> b)
    {
        b.ToTable("QuestionOptions", "learn", t => t.HasCheckConstraint("CK_Options_Ordinal", "[Ordinal] > 0"));
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.QuestionId, x.Ordinal }).IsUnique();
        b.Property(x => x.Text).HasMaxLength(1000).IsRequired();
        // "Exactly one correct option" is enforced at publish time (a filtered unique index would make
        // switching the correct option order-dependent within one batch).
    }
}

internal sealed class AttemptConfiguration : IEntityTypeConfiguration<Attempt>
{
    public void Configure(EntityTypeBuilder<Attempt> b)
    {
        b.ToTable("Attempts", "learn", t => t.HasCheckConstraint("CK_Attempts_Score", "[ScorePercent] IS NULL OR [ScorePercent] BETWEEN 0 AND 100"));
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.ProjectId, x.Id }).HasName("UQ_Attempts_Project_Id");
        b.Property(x => x.Status).HasDefaultValue(AttemptStatus.InProgress).HasSentinel(AttemptStatus.InProgress);
        b.Property(x => x.ScorePercent).HasPrecision(5, 2);
        b.Property(x => x.StartedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.Property(x => x.RowVersion).IsRowVersion().HasColumnName("Version");
        b.HasIndex(x => new { x.UserId, x.AssessmentId, x.StartedUtc }).IsDescending(false, false, true);
        b.HasOne<Assessment>().WithMany()
            .HasForeignKey(x => new { x.ProjectId, x.AssessmentId })
            .HasPrincipalKey(a => new { a.ProjectId, a.Id })
            .OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        b.HasMany(x => x.Answers).WithOne().HasForeignKey(a => a.AttemptId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Answers).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class AttemptAnswerConfiguration : IEntityTypeConfiguration<AttemptAnswer>
{
    public void Configure(EntityTypeBuilder<AttemptAnswer> b)
    {
        b.ToTable("AttemptAnswers", "learn", t => t.HasCheckConstraint("CK_Answers_Points", "[AwardedPoints] IS NULL OR [AwardedPoints] >= 0"));
        b.HasKey(x => new { x.AttemptId, x.QuestionId });
        b.Property(x => x.AwardedPoints).HasPrecision(8, 2);
        b.HasOne<Question>().WithMany().HasForeignKey(x => x.QuestionId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<QuestionOption>().WithMany().HasForeignKey(x => x.OptionId).OnDelete(DeleteBehavior.NoAction);
    }
}

// ───────────── ops ─────────────

internal sealed class JobConfiguration : IEntityTypeConfiguration<Job>
{
    public void Configure(EntityTypeBuilder<Job> b)
    {
        b.ToTable("Jobs", "ops", t =>
        {
            t.HasCheckConstraint("CK_Jobs_Target",
                "([Kind] = 'RunWorkflow' AND [WorkflowRunId] IS NOT NULL AND [DocumentVersionId] IS NULL) OR " +
                "([Kind] <> 'RunWorkflow' AND [DocumentVersionId] IS NOT NULL AND [WorkflowRunId] IS NULL)");
            t.HasCheckConstraint("CK_Jobs_Attempts", "[AttemptCount] >= 0 AND [AttemptCount] <= [MaxAttempts]");
            t.HasCheckConstraint("CK_Jobs_Progress", "[ProgressPercent] <= 100");
            t.HasCheckConstraint("CK_Jobs_Lease", "[Status] <> 'Running' OR ([LeaseToken] IS NOT NULL AND [LeaseUntilUtc] IS NOT NULL)");
        });
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.ProjectId, x.IdempotencyKey }).IsUnique();
        b.HasIndex(x => new { x.Status, x.AvailableUtc, x.Id }).IncludeProperties(x => new { x.LeaseUntilUtc, x.AttemptCount });
        b.HasIndex(x => new { x.Status, x.LeaseUntilUtc });
        b.HasIndex(x => x.DocumentVersionId);
        b.HasIndex(x => x.WorkflowRunId);
        b.Property(x => x.Status).HasDefaultValue(JobStatus.Pending).HasSentinel(JobStatus.Pending);
        b.Property(x => x.Stage).HasMaxLength(80);
        b.Property(x => x.WorkerId).HasMaxLength(100);
        b.Property(x => x.IdempotencyKey).HasMaxLength(160).IsRequired();
        b.Property(x => x.ErrorCode).HasMaxLength(80);
        b.Property(x => x.MaxAttempts).HasDefaultValue(3);
        b.Property(x => x.CancelRequested).HasDefaultValue(false);
        b.Property(x => x.CreatedUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.Property(x => x.RowVersion).IsRowVersion().HasColumnName("Version");
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RequestedByUserId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<DocumentVersion>().WithMany().HasForeignKey(x => x.DocumentVersionId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<WorkflowRun>().WithMany().HasForeignKey(x => x.WorkflowRunId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class OutboxEventConfiguration : IEntityTypeConfiguration<OutboxEvent>
{
    public void Configure(EntityTypeBuilder<OutboxEvent> b)
    {
        b.ToTable("OutboxEvents", "ops", t => t.HasCheckConstraint("CK_Outbox_Payload", "ISJSON([PayloadJson]) = 1"));
        b.HasKey(x => x.Id);
        b.Property(x => x.EventType).HasMaxLength(100).IsRequired();
        b.Property(x => x.PayloadJson).IsRequired();
        b.Property(x => x.Attempts).HasDefaultValue(0);
        b.HasIndex(x => x.AvailableUtc).HasFilter("[PublishedUtc] IS NULL").HasDatabaseName("IX_Outbox_Unpublished");
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> b)
    {
        b.ToTable("AuditLogs", "ops", t => t.HasCheckConstraint("CK_Audit_Detail", "[DetailJson] IS NULL OR ISJSON([DetailJson]) = 1"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Action).HasMaxLength(80).IsRequired();
        b.Property(x => x.EntityType).HasMaxLength(80).IsRequired();
        b.Property(x => x.EntityKey).HasMaxLength(120).IsRequired();
        b.Property(x => x.OccurredUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        b.HasIndex(x => new { x.ProjectId, x.OccurredUtc }).IsDescending(false, true);
        b.HasIndex(x => x.CorrelationId);
        b.HasIndex(x => x.OccurredUtc);
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.NoAction);
    }
}
