using KnowledgeBase.Domain.Common;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.Events;
using KnowledgeBase.Domain.Exceptions;

namespace KnowledgeBase.Domain.Entities.Workflows;

/// <summary>Orchestrator execution (ai.WorkflowRuns). InputJson/ResultJson hold typed, ID-only parameters.</summary>
public sealed class WorkflowRun : AggregateRoot<long>, IProjectOwned, IHasRowVersion
{
    private WorkflowRun() { }

    public long ProjectId { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public WorkflowKind Kind { get; private set; }
    public WorkflowStatus Status { get; private set; }
    public Guid CorrelationId { get; private set; }
    public string InputJson { get; private set; } = "{}";
    public string? ResultJson { get; private set; }
    public string? ErrorCode { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? CompletedUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    public static WorkflowRun Request(long projectId, Guid userId, WorkflowKind kind, string inputJson, Guid correlationId, DateTime nowUtc) => new()
    {
        ProjectId = projectId,
        RequestedByUserId = userId,
        Kind = kind,
        Status = WorkflowStatus.Pending,
        InputJson = string.IsNullOrWhiteSpace(inputJson) ? "{}" : inputJson,
        CorrelationId = correlationId,
        CreatedUtc = nowUtc
    };

    public void Start()
    {
        if (Status is WorkflowStatus.Succeeded or WorkflowStatus.Cancelled)
            throw new DomainRuleException($"Workflow already {Status}.");
        Status = WorkflowStatus.Running;
        ErrorCode = null;
    }

    public void Succeed(string resultJson, DateTime nowUtc)
    {
        Status = WorkflowStatus.Succeeded;
        ResultJson = resultJson;
        CompletedUtc = nowUtc;
    }

    public void Fail(string errorCode, DateTime nowUtc)
    {
        Status = WorkflowStatus.Failed;
        ErrorCode = errorCode.Length > 80 ? errorCode[..80] : errorCode;
        CompletedUtc = nowUtc;
    }

    public void Cancel(DateTime nowUtc)
    {
        if (Status is WorkflowStatus.Succeeded or WorkflowStatus.Failed) return;
        Status = WorkflowStatus.Cancelled;
        CompletedUtc = nowUtc;
    }
}

/// <summary>Individual agent step (ai.AgentExecutions). Observable metrics only — never private reasoning.</summary>
public sealed class AgentExecution : Entity<long>, IProjectOwned
{
    private AgentExecution() { }

    public long ProjectId { get; private set; }
    public long WorkflowRunId { get; private set; }
    public int StepNo { get; private set; }
    public int AttemptNo { get; private set; }
    public string AgentName { get; private set; } = default!;
    public long? PromptVersionId { get; private set; }
    public string ModelName { get; private set; } = default!;
    public AgentStepStatus Status { get; private set; }
    public DateTime StartedUtc { get; private set; }
    public DateTime? EndedUtc { get; private set; }
    public int? InputTokens { get; private set; }
    public int? OutputTokens { get; private set; }
    public string? ErrorCode { get; private set; }

    public static AgentExecution Begin(long projectId, long runId, int stepNo, int attemptNo, string agentName, long? promptVersionId, string modelName, DateTime nowUtc) => new()
    {
        ProjectId = projectId,
        WorkflowRunId = runId,
        StepNo = stepNo,
        AttemptNo = attemptNo,
        AgentName = agentName,
        PromptVersionId = promptVersionId,
        ModelName = modelName,
        Status = AgentStepStatus.Running,
        StartedUtc = nowUtc
    };

    public void Succeed(int? inputTokens, int? outputTokens, DateTime nowUtc)
    {
        Status = AgentStepStatus.Succeeded;
        InputTokens = inputTokens is < 0 ? 0 : inputTokens;
        OutputTokens = outputTokens is < 0 ? 0 : outputTokens;
        EndedUtc = nowUtc;
    }

    public void Fail(string errorCode, DateTime nowUtc)
    {
        Status = AgentStepStatus.Failed;
        ErrorCode = errorCode.Length > 80 ? errorCode[..80] : errorCode;
        EndedUtc = nowUtc;
    }
}

/// <summary>Approved prompt configuration (ai.PromptVersions). Versions are immutable.</summary>
public sealed class PromptVersion : Entity<long>
{
    private PromptVersion() { }

    public string Name { get; private set; } = default!;
    public int RevisionNo { get; private set; }
    public string Template { get; private set; } = default!;
    public bool IsActive { get; private set; }
    public DateTime CreatedUtc { get; private set; }

    public static PromptVersion Create(string name, int revisionNo, string template, bool active, DateTime nowUtc) => new()
    {
        Name = Guard.Required(name, "Prompt name", 100),
        RevisionNo = revisionNo,
        Template = Guard.Required(template, "Template", 100_000),
        IsActive = active,
        CreatedUtc = nowUtc
    };

    public void Deactivate() => IsActive = false;
}

/// <summary>Generated documentation revision (ai.GeneratedArtifacts). Content lives in a document version file.</summary>
public sealed class GeneratedArtifact : AggregateRoot<long>, IProjectOwned
{
    private GeneratedArtifact() { }

    public long ProjectId { get; private set; }
    public long WorkflowRunId { get; private set; }
    public string Title { get; private set; } = default!;
    public ArtifactKind Kind { get; private set; }
    public int RevisionNo { get; private set; }
    public long DocumentVersionId { get; private set; }
    public ReviewStatus Status { get; private set; }
    public Guid? ReviewedByUserId { get; private set; }
    public DateTime? ReviewedUtc { get; private set; }
    public string? ReviewComment { get; private set; }

    public static GeneratedArtifact Draft(long projectId, long workflowRunId, string title, ArtifactKind kind, int revisionNo, long documentVersionId) => new()
    {
        ProjectId = projectId,
        WorkflowRunId = workflowRunId,
        Title = Guard.Required(title, "Title", 200),
        Kind = kind,
        RevisionNo = revisionNo,
        DocumentVersionId = documentVersionId,
        Status = ReviewStatus.Draft
    };

    /// <summary>Only an authorized human review command may approve; agents never self-approve.</summary>
    public void Approve(Guid reviewerId, string? comment, DateTime nowUtc)
    {
        if (Status != ReviewStatus.Draft) throw new DomainRuleException("Only drafts can be reviewed.");
        Status = ReviewStatus.Approved;
        ReviewedByUserId = reviewerId;
        ReviewedUtc = nowUtc;
        ReviewComment = Guard.Optional(comment, "Comment", 2000);
        Raise(new ArtifactReviewed(this, nowUtc));
    }

    public void RequestChanges(Guid reviewerId, string comment, DateTime nowUtc)
    {
        if (Status != ReviewStatus.Draft) throw new DomainRuleException("Only drafts can be reviewed.");
        Status = ReviewStatus.Rejected;
        ReviewedByUserId = reviewerId;
        ReviewedUtc = nowUtc;
        ReviewComment = Guard.Required(comment, "Comment", 2000);
        Raise(new ArtifactReviewed(this, nowUtc));
    }
}

/// <summary>Missing or weak project knowledge (ai.KnowledgeGaps). Humans confirm resolution.</summary>
public sealed class KnowledgeGap : AggregateRoot<long>, IProjectOwned, IHasRowVersion
{
    private KnowledgeGap() { }

    public long ProjectId { get; private set; }
    public long? WorkflowRunId { get; private set; }
    public string Topic { get; private set; } = default!;
    public string Description { get; private set; } = default!;
    public GapSeverity Severity { get; private set; }
    public GapStatus Status { get; private set; }
    public Guid? AssignedUserId { get; private set; }
    public string? ResolutionNote { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? ResolvedUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    public static KnowledgeGap Create(long projectId, long? runId, string topic, string description, GapSeverity severity, DateTime nowUtc) => new()
    {
        ProjectId = projectId,
        WorkflowRunId = runId,
        Topic = Guard.Required(topic, "Topic", 200),
        Description = Guard.Required(description, "Description", 2000),
        Severity = severity,
        Status = GapStatus.Open,
        CreatedUtc = nowUtc
    };

    public void Assign(Guid? userId)
    {
        EnsureOpen();
        AssignedUserId = userId;
        if (userId is not null && Status == GapStatus.Open) Status = GapStatus.InProgress;
    }

    public void ChangeSeverity(GapSeverity severity)
    {
        EnsureOpen();
        Severity = severity;
    }

    public void Resolve(string note, DateTime nowUtc)
    {
        EnsureOpen();
        ResolutionNote = Guard.Required(note, "Resolution evidence", 2000);
        Status = GapStatus.Resolved;
        ResolvedUtc = nowUtc;
    }

    public void Dismiss(string? note, DateTime nowUtc)
    {
        EnsureOpen();
        ResolutionNote = Guard.Optional(note, "Note", 2000);
        Status = GapStatus.Dismissed;
        ResolvedUtc = nowUtc;
    }

    public void Reopen()
    {
        Status = AssignedUserId is null ? GapStatus.Open : GapStatus.InProgress;
        ResolvedUtc = null;
    }

    private void EnsureOpen()
    {
        if (Status is GapStatus.Resolved or GapStatus.Dismissed) throw new DomainRuleException("Gap is closed; reopen it first.");
    }
}
