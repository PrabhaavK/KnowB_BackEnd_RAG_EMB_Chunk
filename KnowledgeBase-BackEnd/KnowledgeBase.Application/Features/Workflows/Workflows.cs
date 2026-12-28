using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Security;
using KnowledgeBase.Application.Services;
using KnowledgeBase.Domain.Entities.Workflows;
using KnowledgeBase.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Application.Features.Workflows;

// Typed workflow inputs (persisted in ai.WorkflowRuns.InputJson). SessionId/PlanId-style ids are listed first
// so related records can be located with a simple prefix match.

public sealed record KtSummaryInput(long SessionId, long TranscriptId);

public sealed record DocumentationInput(string Title, ArtifactKind Kind, IReadOnlyList<long> SourceDocumentIds, string? Instructions,
    long? PreviousArtifactId = null, int RevisionNo = 1);

public sealed record OnboardingInput(Guid AssignedUserId, string Title, string? Focus, DateTime? DueUtc, IReadOnlyList<long>? SourceDocumentIds);

public sealed record AssessmentInput(string Title, string? Topic, IReadOnlyList<long>? SourceDocumentIds, int QuestionCount, decimal PassPercent);

public sealed record GapAnalysisInput(IReadOnlyList<string> Topics);

/// <summary>Result ids written by workflows (ai.WorkflowRuns.ResultJson).</summary>
public sealed record WorkflowResult(long? ArtifactId = null, long? PlanId = null, long? AssessmentId = null,
    IReadOnlyList<long>? GapIds = null, int? CoveredTopics = null, IReadOnlyList<string>? Warnings = null);

public sealed record WorkflowStartedDto(long WorkflowRunId, long JobId);

public sealed record AgentStepDto(int StepNo, int AttemptNo, string AgentName, string ModelName, string Status,
    DateTime StartedUtc, DateTime? EndedUtc, int? InputTokens, int? OutputTokens, string? ErrorCode);

public sealed record WorkflowRunDto(long Id, long ProjectId, string Kind, string Status, DateTime CreatedUtc, DateTime? CompletedUtc,
    string? ErrorCode, WorkflowResult? Result, IReadOnlyList<AgentStepDto> Steps, long? JobId);

/// <summary>Creates a workflow run plus its durable job in one transaction.</summary>
public sealed class WorkflowLauncher(IApplicationDbContext db, JobScheduler scheduler, IClock clock)
{
    public async Task<WorkflowStartedDto> LaunchAsync<TInput>(long projectId, Guid userId, WorkflowKind kind, TInput input, CancellationToken ct)
    {
        var now = clock.UtcNow;
        await using var tx = await db.BeginTransactionAsync(ct);
        var run = WorkflowRun.Request(projectId, userId, kind, Json.Serialize(input), Guid.NewGuid(), now);
        db.WorkflowRuns.Add(run);
        await db.SaveChangesAsync(ct);
        var job = scheduler.EnqueueWorkflowJob(projectId, userId, run.Id, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new WorkflowStartedDto(run.Id, job.Id);
    }
}

public sealed record GetWorkflowRunQuery(long ProjectId, long RunId) : IQuery<WorkflowRunDto>, IProjectScoped;

internal sealed class GetWorkflowRunHandler(IApplicationDbContext db, IProjectAccess access) : IQueryHandler<GetWorkflowRunQuery, WorkflowRunDto>
{
    public async Task<WorkflowRunDto> Handle(GetWorkflowRunQuery q, CancellationToken ct)
    {
        await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var run = await db.WorkflowRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == q.RunId && r.ProjectId == q.ProjectId, ct)
                  ?? throw new NotFoundException("Workflow run not found.");
        var steps = await db.AgentExecutions.AsNoTracking().Where(a => a.WorkflowRunId == run.Id)
            .OrderBy(a => a.StepNo).ThenBy(a => a.AttemptNo)
            .Select(a => new AgentStepDto(a.StepNo, a.AttemptNo, a.AgentName, a.ModelName, a.Status.ToString(), a.StartedUtc, a.EndedUtc,
                a.InputTokens, a.OutputTokens, a.ErrorCode))
            .ToListAsync(ct);
        var jobId = await db.Jobs.Where(j => j.WorkflowRunId == run.Id).OrderByDescending(j => j.Id).Select(j => (long?)j.Id).FirstOrDefaultAsync(ct);
        return new WorkflowRunDto(run.Id, run.ProjectId, run.Kind.ToString(), run.Status.ToString(), run.CreatedUtc, run.CompletedUtc,
            run.ErrorCode, Json.Deserialize<WorkflowResult>(run.ResultJson), steps, jobId);
    }
}
