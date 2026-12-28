using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Features.Workflows;
using KnowledgeBase.Application.Security;
using KnowledgeBase.Domain.Entities.Operations;
using KnowledgeBase.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Application.Features.Jobs;

public sealed record JobDto(long Id, long ProjectId, string ProjectName, string Kind, string Status, int ProgressPercent, string? Stage,
    int AttemptCount, int MaxAttempts, string? ErrorCode, DateTime CreatedUtc, DateTime? CompletedUtc, DateTime AvailableUtc,
    long? DocumentVersionId, long? DocumentId, string? DocumentTitle, long? WorkflowRunId, string? WorkflowKind,
    Guid RequestedByUserId, string RequestedBy, bool CanRetry, bool CanCancel);

public sealed record JobDetailDto(JobDto Job, WorkflowRunDto? Workflow);

internal static class JobAccess
{
    public static async Task EnsureCanOperateAsync(IProjectAccess access, ICurrentUser user, Job job, bool write, CancellationToken ct)
    {
        if (user.HasPermission(SystemPermissions.JobsOperate)) return;
        var info = await access.EnsureAsync(job.ProjectId, ProjectPermission.View, ct);
        if (!write) return;
        var allowed = job.RequestedByUserId == user.UserId
                      || (job.Kind == JobKind.RunWorkflow ? info.Has(ProjectPermission.GenerateContent) : info.Has(ProjectPermission.ManageDocuments));
        if (!allowed) throw new ForbiddenException("You cannot change this job.");
    }
}

public sealed record ListJobsQuery(long? ProjectId, ListRequest List) : IQuery<PagedResult<JobDto>>;

internal sealed class ListJobsHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IUserDirectory users)
    : IQueryHandler<ListJobsQuery, PagedResult<JobDto>>
{
    internal static readonly ListSpec<Job> Spec = new ListSpec<Job>()
        .Column("id", x => x.Id).Column("projectId", x => x.ProjectId).Column("kind", x => x.Kind).Column("status", x => x.Status)
        .Column("progressPercent", x => x.ProgressPercent).Column("stage", x => x.Stage).Column("attemptCount", x => x.AttemptCount)
        .Column("errorCode", x => x.ErrorCode).Column("createdUtc", x => x.CreatedUtc).Column("completedUtc", x => x.CompletedUtc)
        .Searchable(x => x.Stage, x => x.ErrorCode)
        .DefaultSort("-id");

    public async Task<PagedResult<JobDto>> Handle(ListJobsQuery q, CancellationToken ct)
    {
        var query = db.Jobs.AsNoTracking().AsQueryable();
        var operatorView = user.HasPermission(SystemPermissions.JobsOperate);
        if (q.ProjectId is { } pid)
        {
            if (!operatorView) await access.EnsureAsync(pid, ProjectPermission.View, ct);
            query = query.Where(j => j.ProjectId == pid);
        }
        else if (!operatorView)
        {
            var ids = await access.GetAccessibleProjectIdsAsync(ct);
            query = query.Where(j => ids.Contains(j.ProjectId));
        }

        var page = await Spec.ToPageAsync(query, q.List, ct);
        var items = await JobMapping.MapAsync(db, users, page.Items.ToList(), ct);
        return new PagedResult<JobDto>(items, page.Page, page.PageSize, page.Total);
    }
}

internal static class JobMapping
{
    public static async Task<IReadOnlyList<JobDto>> MapAsync(IApplicationDbContext db, IUserDirectory users, IReadOnlyList<Job> jobs, CancellationToken ct)
    {
        var projectIds = jobs.Select(j => j.ProjectId).Distinct().ToList();
        var projects = await db.Projects.AsNoTracking().Where(p => projectIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var versionIds = jobs.Where(j => j.DocumentVersionId != null).Select(j => j.DocumentVersionId!.Value).Distinct().ToList();
        var versions = await db.DocumentVersions.AsNoTracking().Where(v => versionIds.Contains(v.Id))
            .Select(v => new { v.Id, v.DocumentId, v.Document!.Title }).ToDictionaryAsync(v => v.Id, ct);
        var runIds = jobs.Where(j => j.WorkflowRunId != null).Select(j => j.WorkflowRunId!.Value).Distinct().ToList();
        var runs = await db.WorkflowRuns.AsNoTracking().Where(r => runIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Kind, ct);
        var names = await users.GetUsersAsync(jobs.Select(j => j.RequestedByUserId), ct);

        return jobs.Select(j =>
        {
            var v = j.DocumentVersionId is { } vid ? versions.GetValueOrDefault(vid) : null;
            var kind = j.WorkflowRunId is { } rid && runs.TryGetValue(rid, out var k) ? k.ToString() : null;
            return new JobDto(j.Id, j.ProjectId, projects.GetValueOrDefault(j.ProjectId) ?? "Unknown", j.Kind.ToString(), j.Status.ToString(),
                j.ProgressPercent, j.Stage, j.AttemptCount, j.MaxAttempts, j.ErrorCode, j.CreatedUtc, j.CompletedUtc, j.AvailableUtc,
                j.DocumentVersionId, v?.DocumentId, v?.Title, j.WorkflowRunId, kind, j.RequestedByUserId,
                names.GetValueOrDefault(j.RequestedByUserId)?.DisplayName ?? "System",
                j.Status is JobStatus.Failed or JobStatus.Cancelled, !j.IsTerminal && !j.CancelRequested);
        }).ToList();
    }
}

public sealed record GetJobQuery(long JobId) : IQuery<JobDetailDto>;

internal sealed class GetJobHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IUserDirectory users, IDispatcher dispatcher)
    : IQueryHandler<GetJobQuery, JobDetailDto>
{
    public async Task<JobDetailDto> Handle(GetJobQuery q, CancellationToken ct)
    {
        var job = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == q.JobId, ct) ?? throw new NotFoundException("Job not found.");
        await JobAccess.EnsureCanOperateAsync(access, user, job, write: false, ct);
        var dto = (await JobMapping.MapAsync(db, users, [job], ct))[0];
        WorkflowRunDto? workflow = null;
        if (job.WorkflowRunId is { } rid)
        {
            if (user.HasPermission(SystemPermissions.JobsOperate) && await access.TryGetAsync(job.ProjectId, user.UserId, ct) is null)
                workflow = null; // operators see job health, not project content
            else
                workflow = await dispatcher.Send(new GetWorkflowRunQuery(job.ProjectId, rid), ct);
        }
        return new JobDetailDto(dto, workflow);
    }
}

public sealed record RetryJobCommand(long JobId) : ICommand<Unit>;

internal sealed class RetryJobHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IClock clock) : ICommandHandler<RetryJobCommand, Unit>
{
    public async Task<Unit> Handle(RetryJobCommand c, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == c.JobId, ct) ?? throw new NotFoundException("Job not found.");
        await JobAccess.EnsureCanOperateAsync(access, user, job, write: true, ct);
        if (job.DocumentVersionId is { } vid)
        {
            var revoked = await db.DocumentVersions.Where(v => v.Id == vid).Select(v => v.Document!.IsRevoked).FirstOrDefaultAsync(ct);
            if (revoked && job.Kind != JobKind.Cleanup) throw new ConflictException("The document was revoked; this job cannot be retried.");
        }
        job.Retry(clock.UtcNow);
        if (job.WorkflowRunId is { } rid)
        {
            var run = await db.WorkflowRuns.FirstAsync(r => r.Id == rid, ct);
            if (run.Status is WorkflowStatus.Failed or WorkflowStatus.Cancelled) run.Start();
        }
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record CancelJobCommand(long JobId) : ICommand<Unit>;

internal sealed class CancelJobHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IClock clock) : ICommandHandler<CancelJobCommand, Unit>
{
    public async Task<Unit> Handle(CancelJobCommand c, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == c.JobId, ct) ?? throw new NotFoundException("Job not found.");
        await JobAccess.EnsureCanOperateAsync(access, user, job, write: true, ct);
        job.RequestCancel(clock.UtcNow);
        if (job.Status == JobStatus.Cancelled && job.WorkflowRunId is { } rid)
        {
            var run = await db.WorkflowRuns.FirstAsync(r => r.Id == rid, ct);
            run.Cancel(clock.UtcNow);
        }
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}
