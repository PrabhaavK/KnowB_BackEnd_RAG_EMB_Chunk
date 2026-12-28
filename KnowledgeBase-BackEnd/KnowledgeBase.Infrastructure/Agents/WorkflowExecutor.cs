using KnowledgeBase.Application.Abstractions.Agents;
using KnowledgeBase.Application.Abstractions.Documents;
using KnowledgeBase.Application.Abstractions.Indexing;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Security;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Infrastructure.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Infrastructure.Agents;

/// <summary>
/// Routes a queued run to its typed workflow after re-authorizing the requester (deterministic C#, not the model).
/// Persists Running/Succeeded/Failed and notifies subscribers. Only humans approve outputs.
/// </summary>
public sealed class WorkflowExecutor(IApplicationDbContext db, IProjectAccess access, IEnumerable<IAgentWorkflow> workflows,
    IRealtimeNotifier notifier, IClock clock, IOptions<AgentOptions> options) : IWorkflowExecutor
{
    public async Task ExecuteAsync(ClaimedJob job, IJobProgressReporter progress, CancellationToken ct)
    {
        var run = await db.WorkflowRuns.FirstOrDefaultAsync(r => r.Id == job.WorkflowRunId && r.ProjectId == job.ProjectId, ct)
                  ?? throw new UnsupportedDocumentException("run_missing", "Workflow run not found.");
        if (run.Status is WorkflowStatus.Succeeded or WorkflowStatus.Cancelled) return;

        var required = run.Kind switch
        {
            WorkflowKind.OnboardingGuide => ProjectPermission.View,
            WorkflowKind.Assessment => ProjectPermission.ManageAssessments,
            WorkflowKind.GapAnalysis => ProjectPermission.ManageGaps,
            _ => ProjectPermission.GenerateContent
        };
        var info = await access.TryGetAsync(run.ProjectId, run.RequestedByUserId, ct);
        if (info is null || !info.Has(required))
        {
            run.Fail("requester_access_revoked", clock.UtcNow);
            await db.SaveChangesAsync(ct);
            throw new UnsupportedDocumentException("requester_access_revoked", "The requester no longer has access to run this workflow.");
        }

        var workflow = workflows.FirstOrDefault(w => w.Kind == run.Kind)
                       ?? throw new UnsupportedDocumentException("unknown_workflow", $"No workflow registered for {run.Kind}.");
        run.Start();
        await db.SaveChangesAsync(ct);
        await progress.ReportAsync(5, $"{run.Kind}: started", ct);

        var ctx = new AgentContext(run, job.AttemptCount, options.Value);
        try
        {
            var result = await workflow.ExecuteAsync(run, ctx, progress, ct);
            run.Succeed(Json.Serialize(result), clock.UtcNow);
            await db.SaveChangesAsync(CancellationToken.None);
            await notifier.ProjectEventAsync(run.ProjectId, "workflowCompleted",
                new { runId = run.Id, kind = run.Kind.ToString(), result }, CancellationToken.None);
        }
        catch (OperationCanceledException) { throw; }
        catch (LeaseLostException) { throw; }
        catch (Exception ex)
        {
            var code = ex switch
            {
                AgentOutputException a => a.Code,
                AgentBudgetExceededException => "budget_exceeded",
                Application.Abstractions.AI.AiProviderException p => p.Code,
                UnsupportedDocumentException u => u.Code,
                _ => "workflow_failed"
            };
            run.Fail(code, clock.UtcNow);
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }
}
