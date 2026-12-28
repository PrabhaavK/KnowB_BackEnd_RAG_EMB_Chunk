using System.Globalization;
using System.Text;
using KnowBase.API.Contracts;
using KnowledgeBase.Application.Abstractions.AI;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Features.Administration;
using KnowledgeBase.Application.Features.Assessments;
using KnowledgeBase.Application.Features.KnowledgeGaps;
using KnowledgeBase.Application.Features.Onboarding;
using KnowledgeBase.Application.Features.Workflows;
using KnowledgeBase.Domain.Enums;
using Microsoft.AspNetCore.Mvc;

namespace KnowBase.API.Controllers;

/// <summary>AI-generated onboarding plans and their tasks.</summary>
[Tags("Onboarding")]
public sealed class OnboardingController : ApiControllerBase
{
    /// <summary>Lists onboarding plans (managers see all; others see their own).</summary>
    /// <remarks>Columns: <c>title, status, dueUtc, createdUtc, taskCount, completedTasks</c>. Default sort: <c>-createdUtc</c>.</remarks>
    /// <param name="projectId">Project id.</param>
    /// <param name="list">Paging, sorting, search and filters.</param>
    /// <param name="mine">Only plans assigned to me.</param>
    [HttpGet("projects/{projectId:long}/onboarding")]
    [ProducesResponseType<PagedResult<PlanListItemDto>>(StatusCodes.Status200OK)]
    public Task<PagedResult<PlanListItemDto>> List(long projectId, [FromQuery] ListQueryParameters list, [FromQuery] bool mine = false) =>
        Send(new ListPlansQuery(projectId, list.ToRequest(), mine));

    /// <summary>Generates an onboarding plan for a member from project knowledge.</summary>
    /// <response code="202">Workflow started.</response>
    [HttpPost("projects/{projectId:long}/onboarding")]
    [ProducesResponseType<WorkflowStartedDto>(StatusCodes.Status202Accepted)]
    public async Task<ActionResult<WorkflowStartedDto>> Generate(long projectId, GeneratePlanRequest r) =>
        Accepted(await Send(new GeneratePlanCommand(projectId, r.AssignedUserId, r.Title, r.Focus, r.DueUtc, r.SourceDocumentIds)));

    /// <summary>Returns a plan with its tasks and linked sources.</summary>
    [HttpGet("projects/{projectId:long}/onboarding/{planId:long}")]
    [ProducesResponseType<PlanDetailDto>(StatusCodes.Status200OK)]
    public Task<PlanDetailDto> Get(long projectId, long planId) => Send(new GetPlanQuery(projectId, planId));

    /// <summary>Changes plan status: <c>activate</c>, <c>complete</c> or <c>cancel</c>.</summary>
    /// <response code="204">Changed.</response>
    [HttpPost("projects/{projectId:long}/onboarding/{planId:long}/status")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Status(long projectId, long planId, ActionRequest r)
    {
        await Send(new ChangePlanStatusCommand(projectId, planId, r.Action));
        return NoContent();
    }

    /// <summary>Marks a task done or not done; returns the new plan progress.</summary>
    [HttpPut("projects/{projectId:long}/onboarding/{planId:long}/tasks/{taskId:long}")]
    [ProducesResponseType<ProgressResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ProgressResponse>> SetTask(long projectId, long planId, long taskId, TaskCompletionRequest r) =>
        Ok(new ProgressResponse(await Send(new SetPlanTaskCompletionCommand(projectId, planId, taskId, r.Completed))));

    /// <summary>Adds a manual task to a plan.</summary>
    [HttpPost("projects/{projectId:long}/onboarding/{planId:long}/tasks")]
    [ProducesResponseType<IdResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IdResponse>> AddTask(long projectId, long planId, AddTaskRequest r) =>
        Ok(new IdResponse(await Send(new AddPlanTaskCommand(projectId, planId, r.Title, r.Instructions, r.SourceVersionId))));
}

/// <summary>Assessments: authoring, AI generation, publishing, attempts and results.</summary>
[Tags("Assessments")]
public sealed class AssessmentsController : ApiControllerBase
{
    /// <summary>Lists assessments (learners only see published ones), with my attempt statistics.</summary>
    /// <remarks>Columns: <c>title, status, revisionNo, questionCount, passPercent, createdUtc, myAttempts, myBestScore</c>. Default sort: <c>-createdUtc</c>.</remarks>
    [HttpGet("projects/{projectId:long}/assessments")]
    [ProducesResponseType<PagedResult<AssessmentListItemDto>>(StatusCodes.Status200OK)]
    public Task<PagedResult<AssessmentListItemDto>> List(long projectId, [FromQuery] ListQueryParameters list) =>
        Send(new ListAssessmentsQuery(projectId, list.ToRequest()));

    /// <summary>Creates an empty draft assessment.</summary>
    [HttpPost("projects/{projectId:long}/assessments")]
    [ProducesResponseType<IdResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IdResponse>> Create(long projectId, CreateAssessmentRequest r) =>
        Ok(new IdResponse(await Send(new CreateAssessmentCommand(projectId, r.Title, r.PassPercent))));

    /// <summary>Generates a draft assessment with AI from project knowledge.</summary>
    /// <response code="202">Workflow started.</response>
    [HttpPost("projects/{projectId:long}/assessments/generate")]
    [ProducesResponseType<WorkflowStartedDto>(StatusCodes.Status202Accepted)]
    public async Task<ActionResult<WorkflowStartedDto>> Generate(long projectId, GenerateAssessmentRequest r) =>
        Accepted(await Send(new GenerateAssessmentCommand(projectId, r.Title, r.Topic, r.SourceDocumentIds, r.QuestionCount, r.PassPercent)));

    /// <summary>Returns an assessment. Answer keys are included only for editors.</summary>
    [HttpGet("projects/{projectId:long}/assessments/{assessmentId:long}")]
    [ProducesResponseType<AssessmentDetailDto>(StatusCodes.Status200OK)]
    public Task<AssessmentDetailDto> Get(long projectId, long assessmentId) => Send(new GetAssessmentQuery(projectId, assessmentId));

    /// <summary>Updates title and pass mark of a draft.</summary>
    /// <response code="204">Saved.</response>
    [HttpPut("projects/{projectId:long}/assessments/{assessmentId:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Update(long projectId, long assessmentId, UpdateAssessmentRequest r)
    {
        await Send(new UpdateAssessmentDetailsCommand(projectId, assessmentId, r.Title, r.PassPercent));
        return NoContent();
    }

    /// <summary>Adds a multiple-choice question to a draft.</summary>
    [HttpPost("projects/{projectId:long}/assessments/{assessmentId:long}/questions")]
    [ProducesResponseType<IdResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IdResponse>> AddQuestion(long projectId, long assessmentId, QuestionInput r) =>
        Ok(new IdResponse(await Send(new AddQuestionCommand(projectId, assessmentId, r))));

    /// <summary>Updates a question of a draft.</summary>
    /// <response code="204">Saved.</response>
    [HttpPut("projects/{projectId:long}/assessments/{assessmentId:long}/questions/{questionId:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> UpdateQuestion(long projectId, long assessmentId, long questionId, QuestionInput r)
    {
        await Send(new UpdateQuestionCommand(projectId, assessmentId, questionId, r));
        return NoContent();
    }

    /// <summary>Removes a question from a draft.</summary>
    /// <response code="204">Removed.</response>
    [HttpDelete("projects/{projectId:long}/assessments/{assessmentId:long}/questions/{questionId:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveQuestion(long projectId, long assessmentId, long questionId)
    {
        await Send(new RemoveQuestionCommand(projectId, assessmentId, questionId));
        return NoContent();
    }

    /// <summary>Changes status: <c>publish</c>, <c>archive</c> or <c>revise</c> (returns the id of the new draft revision).</summary>
    [HttpPost("projects/{projectId:long}/assessments/{assessmentId:long}/status")]
    [ProducesResponseType<IdResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IdResponse>> Status(long projectId, long assessmentId, ActionRequest r) =>
        Ok(new IdResponse(await Send(new ChangeAssessmentStatusCommand(projectId, assessmentId, r.Action))));

    /// <summary>Starts (or resumes) my attempt on a published assessment.</summary>
    [HttpPost("projects/{projectId:long}/assessments/{assessmentId:long}/attempts")]
    [ProducesResponseType<IdResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IdResponse>> Start(long projectId, long assessmentId) =>
        Ok(new IdResponse(await Send(new StartAttemptCommand(projectId, assessmentId))));

    /// <summary>Submits answers and scores the attempt.</summary>
    [HttpPost("projects/{projectId:long}/attempts/{attemptId:long}/submit")]
    [ProducesResponseType<IdResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IdResponse>> Submit(long projectId, long attemptId, SubmitAttemptRequest r) =>
        Ok(new IdResponse(await Send(new SubmitAttemptCommand(projectId, attemptId, r.Answers))));

    /// <summary>Returns a scored attempt with explanations and sources to review.</summary>
    [HttpGet("projects/{projectId:long}/attempts/{attemptId:long}")]
    [ProducesResponseType<AttemptResultDto>(StatusCodes.Status200OK)]
    public Task<AttemptResultDto> Result(long projectId, long attemptId) => Send(new GetAttemptResultQuery(projectId, attemptId));
}

/// <summary>Knowledge gaps: topics the knowledge base cannot answer yet.</summary>
[Tags("Knowledge gaps")]
public sealed class KnowledgeGapsController : ApiControllerBase
{
    /// <summary>Lists knowledge gaps with summary counts and running analyses.</summary>
    /// <remarks>
    /// Columns: <c>topic, severity, status, assignedUserId, createdUtc, resolvedUtc</c>. <c>severity</c> sorts High → Low,
    /// <c>status</c> sorts Open → InProgress → Resolved → Dismissed. Default sort: <c>status,-severity,-createdUtc</c>.
    /// </remarks>
    [HttpGet("projects/{projectId:long}/knowledge-gaps")]
    [ProducesResponseType<GapListDto>(StatusCodes.Status200OK)]
    public Task<GapListDto> List(long projectId, [FromQuery] ListQueryParameters list) =>
        Send(new ListGapsQuery(projectId, list.ToRequest()));

    /// <summary>Records a gap manually. <c>severity</c>: Low, Medium or High.</summary>
    [HttpPost("projects/{projectId:long}/knowledge-gaps")]
    [ProducesResponseType<IdResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IdResponse>> Create(long projectId, CreateGapRequest r) =>
        Ok(new IdResponse(await Send(new CreateGapCommand(projectId, r.Topic, r.Description, r.Severity))));

    /// <summary>Runs AI gap analysis (expected topics vs. indexed knowledge and unanswered questions).</summary>
    /// <response code="202">Workflow started.</response>
    [HttpPost("projects/{projectId:long}/knowledge-gaps/analyze")]
    [ProducesResponseType<WorkflowStartedDto>(StatusCodes.Status202Accepted)]
    public async Task<ActionResult<WorkflowStartedDto>> Analyze(long projectId, AnalyzeGapsRequest r) =>
        Accepted(await Send(new RunGapAnalysisCommand(projectId, r.Topics)));

    /// <summary>Acts on a gap: <c>assign</c>, <c>severity</c>, <c>resolve</c>, <c>dismiss</c> or <c>reopen</c>.</summary>
    /// <response code="204">Updated.</response>
    [HttpPost("projects/{projectId:long}/knowledge-gaps/{gapId:long}/actions")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Action(long projectId, long gapId, GapActionRequest r)
    {
        await Send(new UpdateGapCommand(projectId, gapId, r.Action, r.AssignedUserId, r.Severity, r.Note));
        return NoContent();
    }
}

/// <summary>Platform administration: users, global roles, audit log and AI diagnostics.</summary>
[Tags("Administration")]
public sealed class AdminController : ApiControllerBase
{
    /// <summary>Lists user accounts (requires <c>users.manage</c>).</summary>
    /// <remarks>
    /// Columns: <c>displayName, email, isActive, emailConfirmed, lockedOut, pendingApproval, createdUtc</c>.
    /// Pending approvals: <c>filter=pendingApproval:eq:true</c>. Default sort: inactive first, newest first.
    /// </remarks>
    [HttpGet("admin/users")]
    [ProducesResponseType<PagedResult<AdminUserDto>>(StatusCodes.Status200OK)]
    public Task<PagedResult<AdminUserDto>> Users([FromQuery] ListQueryParameters list) => Send(new ListUsersQuery(list.ToRequest()));

    /// <summary>Approves a registered account (activates it and sends an email).</summary>
    /// <response code="204">Approved.</response>
    [HttpPost("admin/users/{userId:guid}/approve")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Approve(Guid userId)
    {
        await Send(new ApproveUserCommand(userId));
        return NoContent();
    }

    /// <summary>Activates or deactivates an account. Deactivation signs the user out everywhere.</summary>
    /// <response code="204">Saved.</response>
    [HttpPost("admin/users/{userId:guid}/active")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetActive(Guid userId, SetActiveRequest r)
    {
        await Send(new SetUserActiveCommand(userId, r.Active));
        return NoContent();
    }

    /// <summary>Replaces a user's global roles (<c>Admin, Auditor, Operator, User</c>).</summary>
    /// <response code="204">Saved; the user's tokens are refreshed with the new roles.</response>
    [HttpPut("admin/users/{userId:guid}/roles")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetRoles(Guid userId, SetRolesRequest r)
    {
        await Send(new SetUserRolesCommand(userId, r.Roles));
        return NoContent();
    }

    /// <summary>Lists global roles with their permissions and user counts.</summary>
    [HttpGet("admin/roles")]
    [ProducesResponseType<IReadOnlyList<RoleDto>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<RoleDto>> Roles() => Send(new ListRolesQuery());

    /// <summary>Replaces the permissions of a global role (requires <c>roles.manage</c>).</summary>
    /// <response code="204">Saved.</response>
    [HttpPut("admin/roles/{roleName}/permissions")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetPermissions(string roleName, SetPermissionsRequest r)
    {
        await Send(new SetRolePermissionsCommand(roleName, r.Permissions));
        return NoContent();
    }

    /// <summary>Searches the audit log (requires <c>audit.read</c>).</summary>
    /// <remarks>
    /// Columns: <c>id, occurredUtc, action, entityType, entityKey, outcome, projectId, projectName, actorUserId, correlationId</c>.
    /// Example: <c>filter=outcome:eq:Denied&amp;filter=occurredUtc:gte:2026-12-01</c>. Page size up to 500.
    /// </remarks>
    [HttpGet("admin/audit")]
    [ProducesResponseType<PagedResult<AuditLogDto>>(StatusCodes.Status200OK)]
    public Task<PagedResult<AuditLogDto>> Audit([FromQuery] ListQueryParameters list) => Send(new ListAuditLogsQuery(list.ToRequest()));

    /// <summary>Exports up to 5,000 audit rows matching the same filters as CSV.</summary>
    [HttpGet("admin/audit/export")]
    [Produces("text/csv")]
    [ProducesResponseType<FileContentResult>(StatusCodes.Status200OK, "text/csv")]
    public async Task<IActionResult> ExportAudit([FromQuery] ListQueryParameters list)
    {
        var sb = new StringBuilder("OccurredUtc,Project,Actor,Action,EntityType,EntityKey,Outcome,CorrelationId\n");
        for (var page = 1; page <= 10; page++)
        {
            var result = await Send(new ListAuditLogsQuery(list.ToRequest() with { Page = page, PageSize = 500 }));
            foreach (var a in result.Items)
                sb.AppendLine(string.Join(",", a.OccurredUtc.ToString("u", CultureInfo.InvariantCulture), ProjectsController.Csv(a.ProjectName ?? ""),
                    ProjectsController.Csv(a.ActorName ?? ""), ProjectsController.Csv(a.Action), a.EntityType, ProjectsController.Csv(a.EntityKey), a.Outcome, a.CorrelationId));
            if (page >= result.TotalPages) break;
        }
        return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"audit-{DateTime.UtcNow:yyyyMMddHHmm}.csv");
    }

    /// <summary>Tests the configured chat model and embedding service with a tiny live request (requires <c>jobs.operate</c>).</summary>
    /// <remarks>Use this when chat answers fail: it reports the provider, model, latency and the provider's error code.</remarks>
    [HttpGet("admin/ai/diagnostics")]
    [ProducesResponseType<AiDiagnosticsResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<AiDiagnosticsResponse>> AiDiagnostics([FromServices] IChatModel chat, [FromServices] IEmbeddingService embeddings,
        [FromServices] ICurrentUser user)
    {
        if (!user.HasPermission(SystemPermissions.JobsOperate)) throw new ForbiddenException("Operator permission required.");
        var ct = HttpContext.RequestAborted;

        async Task<AiCheckResult> Check(string model, Func<Task<string>> probe)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var detail = await probe();
                return new AiCheckResult(model, true, (int)sw.ElapsedMilliseconds, null, detail);
            }
            catch (AiProviderException ex)
            {
                return new AiCheckResult(model, false, (int)sw.ElapsedMilliseconds, ex.Code, ex.Message);
            }
        }

        var chatResult = await Check(chat.ModelName, async () =>
        {
            var reply = await chat.CompleteAsync([ChatTurn.User("Reply with the single word: OK")], new ChatRequestOptions(0, 5), ct);
            return $"Model replied: {reply.Content.Trim()}";
        });
        var embeddingResult = await Check(embeddings.ModelName, async () =>
        {
            var vector = await embeddings.EmbedQueryAsync("connectivity test", ct);
            return $"Vector with {vector.Length} dimensions.";
        });
        return Ok(new AiDiagnosticsResponse(chatResult, embeddingResult));
    }
}

/// <summary>Result of one AI provider probe.</summary>
/// <param name="Model">Provider and model, e.g. <c>Groq:llama-3.3-70b-versatile</c>.</param>
/// <param name="Ok">Whether the probe succeeded.</param>
/// <param name="LatencyMs">Round-trip time in milliseconds.</param>
/// <param name="ErrorCode">Error code when it failed (e.g. <c>ai_auth</c>, <c>ai_model_not_found</c>).</param>
/// <param name="Detail">Model reply or provider error message.</param>
public sealed record AiCheckResult(string Model, bool Ok, int LatencyMs, string? ErrorCode, string? Detail);

/// <summary>Chat model and embedding probe results.</summary>
public sealed record AiDiagnosticsResponse(AiCheckResult Chat, AiCheckResult Embeddings);
