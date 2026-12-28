using System.Globalization;
using System.Text;
using KnowBase.API.Contracts;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Features.Projects;
using KnowledgeBase.Application.Features.Reports;
using Microsoft.AspNetCore.Mvc;

namespace KnowBase.API.Controllers;

/// <summary>Project workspaces the current user belongs to, their members and reports.</summary>
[Tags("Projects")]
public sealed class ProjectsController : ApiControllerBase
{
    /// <summary>Lists the projects the current user is a member of.</summary>
    /// <remarks>
    /// Sortable/filterable columns: <c>code, name, status, myRole, documentCount, readyDocumentCount, memberCount, createdUtc, updatedUtc</c>.
    /// Search matches name, code and description. Default sort: <c>-updatedUtc</c>.
    /// </remarks>
    /// <param name="list">Paging, sorting, search and filters.</param>
    /// <param name="includeArchived">Include archived projects.</param>
    [HttpGet("projects")]
    [ProducesResponseType<PagedResult<ProjectSummaryDto>>(StatusCodes.Status200OK)]
    public Task<PagedResult<ProjectSummaryDto>> List([FromQuery] ListQueryParameters list, [FromQuery] bool includeArchived = false) =>
        Send(new ListMyProjectsQuery(list.ToRequest(), includeArchived));

    /// <summary>Creates a project. The creator becomes its Owner.</summary>
    /// <remarks>Requires the <c>projects.create</c> permission. <c>code</c> is unique (letters, digits, '-' and '_').</remarks>
    /// <response code="201">Created; <c>Location</c> points to the project.</response>
    /// <response code="409">The code is already used.</response>
    [HttpPost("projects")]
    [ProducesResponseType<IdResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<ActionResult<IdResponse>> Create(CreateProjectRequest r)
    {
        var id = await Send(new CreateProjectCommand(r.Code, r.Name, r.Description));
        return CreatedAtAction(nameof(Get), new { projectId = id, version = "1" }, new IdResponse(id));
    }

    /// <summary>Returns a project's overview: my role and permissions, statistics and recent documents.</summary>
    /// <response code="404">The project does not exist or the caller is not a member.</response>
    [HttpGet("projects/{projectId:long}")]
    [ProducesResponseType<ProjectOverviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public Task<ProjectOverviewDto> Get(long projectId) => Send(new GetProjectOverviewQuery(projectId));

    /// <summary>Updates name and description (Owner only).</summary>
    /// <response code="204">Saved.</response>
    [HttpPut("projects/{projectId:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Update(long projectId, UpdateProjectRequest r)
    {
        await Send(new UpdateProjectCommand(projectId, r.Name, r.Description));
        return NoContent();
    }

    /// <summary>Archives a project (read-only afterwards).</summary>
    /// <response code="204">Archived.</response>
    [HttpPost("projects/{projectId:long}/archive")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Archive(long projectId)
    {
        await Send(new SetProjectArchivedCommand(projectId, true));
        return NoContent();
    }

    /// <summary>Restores an archived project.</summary>
    /// <response code="204">Restored.</response>
    [HttpPost("projects/{projectId:long}/restore")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Restore(long projectId)
    {
        await Send(new SetProjectArchivedCommand(projectId, false));
        return NoContent();
    }

    /// <summary>Lists project members.</summary>
    /// <remarks>Columns: <c>displayName, email, roleCode, isActive, joinedUtc, revokedUtc</c>. Search: name and email.</remarks>
    [HttpGet("projects/{projectId:long}/members")]
    [ProducesResponseType<PagedResult<MemberDto>>(StatusCodes.Status200OK)]
    public Task<PagedResult<MemberDto>> Members(long projectId, [FromQuery] ListQueryParameters list, [FromQuery] bool includeRevoked = false) =>
        Send(new ListMembersQuery(projectId, list.ToRequest(), includeRevoked));

    /// <summary>Adds an existing active user to the project.</summary>
    /// <remarks>Managers can grant Contributor, Learner and Viewer; only Owners can grant Owner or Manager.</remarks>
    /// <response code="204">Added.</response>
    [HttpPost("projects/{projectId:long}/members")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> AddMember(long projectId, AddMemberRequest r)
    {
        await Send(new AddMemberCommand(projectId, r.Email, r.RoleCode));
        return NoContent();
    }

    /// <summary>Changes a member's project role.</summary>
    /// <response code="204">Changed.</response>
    [HttpPut("projects/{projectId:long}/members/{userId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ChangeRole(long projectId, Guid userId, ChangeRoleRequest r)
    {
        await Send(new ChangeMemberRoleCommand(projectId, userId, r.RoleCode));
        return NoContent();
    }

    /// <summary>Removes a member's access (history is kept).</summary>
    /// <response code="204">Revoked.</response>
    [HttpDelete("projects/{projectId:long}/members/{userId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RevokeMember(long projectId, Guid userId)
    {
        await Send(new RevokeMemberCommand(projectId, userId));
        return NoContent();
    }

    /// <summary>Lists the fixed project roles and their permissions.</summary>
    [HttpGet("project-roles")]
    [ProducesResponseType<IReadOnlyList<ProjectRoleDto>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<ProjectRoleDto>> Roles() => Send(new ListProjectRolesQuery());

    // ───────────── Reports ─────────────

    /// <summary>Project analytics for a period (defaults to the last 30 days).</summary>
    /// <param name="projectId">Project id.</param>
    /// <param name="from">Start (UTC, inclusive).</param>
    /// <param name="to">End (UTC, inclusive).</param>
    [HttpGet("projects/{projectId:long}/reports")]
    [ProducesResponseType<ProjectReportDto>(StatusCodes.Status200OK)]
    public Task<ProjectReportDto> Report(long projectId, [FromQuery] DateTime? from, [FromQuery] DateTime? to) =>
        Send(new GetProjectReportQuery(projectId, from, to));

    /// <summary>Downloads the project report as CSV.</summary>
    [HttpGet("projects/{projectId:long}/reports/export")]
    [Produces("text/csv")]
    [ProducesResponseType<FileContentResult>(StatusCodes.Status200OK, "text/csv")]
    public async Task<IActionResult> ExportReport(long projectId, [FromQuery] DateTime? from, [FromQuery] DateTime? to)
    {
        var r = await Send(new GetProjectReportQuery(projectId, from, to));
        var sb = new StringBuilder();
        sb.AppendLine("Metric,Value");
        void Row(string k, object? v) => sb.AppendLine($"{Csv(k)},{Csv(Convert.ToString(v, CultureInfo.InvariantCulture) ?? "")}");
        Row("Project", r.ProjectName);
        Row("From (UTC)", r.FromUtc.ToString("u"));
        Row("To (UTC)", r.ToUtc.ToString("u"));
        Row("Documents", r.TotalDocuments);
        Row("Ready documents", r.ReadyDocuments);
        Row("Readiness %", r.ReadinessPercent);
        Row("Completed KT sessions", r.CompletedKtSessions);
        Row("Questions asked", r.QuestionsAsked);
        Row("Active chat users", r.ActiveChatUsers);
        Row("Grounded answers %", r.GroundedAnswerPercent);
        Row("Average assessment score", r.AverageAssessmentScore);
        Row("Onboarding completion %", r.OnboardingCompletionPercent);
        foreach (var (k, v) in r.GapsBySeverity) Row($"Open gaps ({k})", v);
        sb.AppendLine().AppendLine("Day,Questions");
        foreach (var d in r.DailyQuestions) sb.AppendLine($"{d.Day:yyyy-MM-dd},{d.Count}");
        sb.AppendLine().AppendLine("Assessment,Attempts,Average score,Passed");
        foreach (var a in r.Assessments) sb.AppendLine($"{Csv(a.Title)},{a.Attempts},{a.AverageScore?.ToString(CultureInfo.InvariantCulture)},{a.Passed}");
        return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"report-{projectId}-{DateTime.UtcNow:yyyyMMdd}.csv");
    }

    internal static string Csv(string s)
    {
        // Neutralize spreadsheet formula injection and quote.
        if (s.Length > 0 && "=+-@".Contains(s[0])) s = "'" + s;
        return $"\"{s.Replace("\"", "\"\"")}\"";
    }
}

/// <summary>
/// Project catalog and access requests. Every signed-in user can browse active projects and request access;
/// project Owners/Managers (or administrators with <c>users.manage</c>) approve or reject. Project knowledge
/// (documents, KT, chat) is only available after approval.
/// </summary>
[Tags("Project access")]
public sealed class ProjectAccessController : ApiControllerBase
{
    /// <summary>Lists all active projects with my membership and request status.</summary>
    /// <remarks>
    /// Shows names, descriptions and sizes only — never content. Columns:
    /// <c>code, name, documentCount, memberCount, ktSessionCount, myRole, myRequestStatus, isMember, updatedUtc</c>.
    /// Default sort: my projects first, then by name.
    /// </remarks>
    /// <param name="list">Paging, sorting, search and filters.</param>
    /// <param name="onlyNotJoined">Only projects I am not a member of.</param>
    [HttpGet("project-catalog")]
    [ProducesResponseType<PagedResult<ProjectCatalogItemDto>>(StatusCodes.Status200OK)]
    public Task<PagedResult<ProjectCatalogItemDto>> Catalog([FromQuery] ListQueryParameters list, [FromQuery] bool onlyNotJoined = false) =>
        Send(new ListProjectCatalogQuery(list.ToRequest(), onlyNotJoined));

    /// <summary>Requests access to a project.</summary>
    /// <remarks>Allowed roles: <c>Viewer</c>, <c>Learner</c> (default) or <c>Contributor</c>. Project Owners/Managers are notified by email.</remarks>
    /// <response code="201">Request created.</response>
    /// <response code="409">Already a member or a request is already pending.</response>
    [HttpPost("projects/{projectId:long}/access-requests")]
    [ProducesResponseType<IdResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<ActionResult<IdResponse>> RequestAccess(long projectId, CreateAccessRequestRequest r)
    {
        var id = await Send(new RequestProjectAccessCommand(projectId, r.RequestedRole, r.Message));
        return StatusCode(StatusCodes.Status201Created, new IdResponse(id));
    }

    /// <summary>Lists access requests.</summary>
    /// <remarks>
    /// <c>scope=decide</c> (default): requests I can approve. <c>scope=mine</c>: my own requests.
    /// Columns: <c>projectId, projectName, projectCode, requestedRole, status, createdUtc, decidedUtc</c>.
    /// Example: <c>filter=status:eq:Pending</c>.
    /// </remarks>
    [HttpGet("access-requests")]
    [ProducesResponseType<PagedResult<AccessRequestDto>>(StatusCodes.Status200OK)]
    public Task<PagedResult<AccessRequestDto>> List([FromQuery] ListQueryParameters list, [FromQuery] string scope = "decide") =>
        Send(new ListAccessRequestsQuery(list.ToRequest(), scope));

    /// <summary>Approves or rejects an access request.</summary>
    /// <remarks>On approval the user becomes a member with <c>role</c> (defaults to the requested role) and is notified by email.</remarks>
    /// <response code="204">Decided.</response>
    /// <response code="422">The request was already decided.</response>
    [HttpPost("access-requests/{requestId:long}/decision")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    public async Task<IActionResult> Decide(long requestId, DecideAccessRequestRequest r)
    {
        await Send(new DecideAccessRequestCommand(requestId, r.Approve, r.Role, r.Note));
        return NoContent();
    }

    /// <summary>Cancels my own pending request.</summary>
    /// <response code="204">Cancelled.</response>
    [HttpDelete("access-requests/{requestId:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Cancel(long requestId)
    {
        await Send(new CancelAccessRequestCommand(requestId));
        return NoContent();
    }
}
