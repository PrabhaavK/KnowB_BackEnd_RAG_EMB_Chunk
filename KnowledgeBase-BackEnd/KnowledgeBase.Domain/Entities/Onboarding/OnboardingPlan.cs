using KnowledgeBase.Domain.Common;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.Exceptions;

namespace KnowledgeBase.Domain.Entities.Onboarding;

/// <summary>Employee learning plan (learn.OnboardingPlans). Progress is derived from completed tasks.</summary>
public sealed class OnboardingPlan : AggregateRoot<long>, IProjectOwned, IHasRowVersion
{
    private readonly List<OnboardingTask> _tasks = new();

    private OnboardingPlan() { }

    public long ProjectId { get; private set; }
    public Guid AssignedUserId { get; private set; }
    public string Title { get; private set; } = default!;
    public PlanStatus Status { get; private set; }
    public DateTime? DueUtc { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    public IReadOnlyCollection<OnboardingTask> Tasks => _tasks.AsReadOnly();

    public static OnboardingPlan CreateDraft(long projectId, Guid assignedUserId, string title, DateTime? dueUtc, DateTime nowUtc) => new()
    {
        ProjectId = projectId,
        AssignedUserId = assignedUserId,
        Title = Guard.Required(title, "Title", 200),
        DueUtc = dueUtc,
        Status = PlanStatus.Draft,
        CreatedUtc = nowUtc
    };

    public OnboardingTask AddTask(string title, string instructions, long? sourceVersionId)
    {
        if (Status is PlanStatus.Completed or PlanStatus.Cancelled) throw new DomainRuleException("Plan is closed.");
        var ordinal = _tasks.Count == 0 ? 1 : _tasks.Max(t => t.Ordinal) + 1;
        var task = OnboardingTask.Create(ProjectId, ordinal, title, instructions, sourceVersionId);
        _tasks.Add(task);
        return task;
    }

    public void Activate()
    {
        if (Status != PlanStatus.Draft) throw new DomainRuleException("Only draft plans can be activated.");
        if (_tasks.Count == 0) throw new DomainRuleException("A plan needs at least one task.");
        Status = PlanStatus.Active;
    }

    public void Cancel()
    {
        if (Status == PlanStatus.Completed) throw new DomainRuleException("Completed plans cannot be cancelled.");
        Status = PlanStatus.Cancelled;
    }

    public void CompleteTask(long taskId, DateTime nowUtc)
    {
        if (Status != PlanStatus.Active) throw new DomainRuleException("Tasks can only be completed on active plans.");
        Find(taskId).Complete(nowUtc);
        if (_tasks.All(t => t.CompletedUtc is not null)) Status = PlanStatus.Completed;
    }

    public void ReopenTask(long taskId)
    {
        if (Status is PlanStatus.Cancelled or PlanStatus.Draft) throw new DomainRuleException("Plan is not active.");
        Find(taskId).Reopen();
        if (Status == PlanStatus.Completed) Status = PlanStatus.Active;
    }

    public int ProgressPercent => _tasks.Count == 0 ? 0 : (int)Math.Round(_tasks.Count(t => t.CompletedUtc is not null) * 100.0 / _tasks.Count);

    private OnboardingTask Find(long id) => _tasks.FirstOrDefault(t => t.Id == id) ?? throw new DomainRuleException("Task not found.");
}

/// <summary>Learning milestone (learn.OnboardingTasks).</summary>
public sealed class OnboardingTask : Entity<long>, IProjectOwned
{
    private OnboardingTask() { }

    public long ProjectId { get; private set; }
    public long PlanId { get; private set; }
    public int Ordinal { get; private set; }
    public string Title { get; private set; } = default!;
    public string Instructions { get; private set; } = default!;
    public long? SourceVersionId { get; private set; }
    public DateTime? CompletedUtc { get; private set; }

    internal static OnboardingTask Create(long projectId, int ordinal, string title, string instructions, long? sourceVersionId) => new()
    {
        ProjectId = projectId,
        Ordinal = ordinal,
        Title = Guard.Required(title, "Task title", 200),
        Instructions = Guard.Required(instructions, "Instructions", 8000),
        SourceVersionId = sourceVersionId
    };

    internal void Complete(DateTime nowUtc) => CompletedUtc ??= nowUtc;
    internal void Reopen() => CompletedUtc = null;
}
