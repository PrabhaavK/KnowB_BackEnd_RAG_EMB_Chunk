using KnowBase.API.Contracts;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Features.Artifacts;
using KnowledgeBase.Application.Features.Jobs;
using KnowledgeBase.Application.Features.KnowledgeTransfer;
using KnowledgeBase.Application.Features.Workflows;
using Microsoft.AspNetCore.Mvc;

namespace KnowBase.API.Controllers;

/// <summary>Knowledge-transfer sessions, transcripts and AI summaries.</summary>
[Tags("KT sessions")]
public sealed class KnowledgeTransferController : ApiControllerBase
{
    /// <summary>Lists KT sessions of a project.</summary>
    /// <remarks>Columns: <c>title, startUtc, endUtc, status, participantCount, transcriptStatus</c>. Default sort: <c>-startUtc</c>.</remarks>
    [HttpGet("projects/{projectId:long}/kt-sessions")]
    [ProducesResponseType<PagedResult<KtSessionListItemDto>>(StatusCodes.Status200OK)]
    public Task<PagedResult<KtSessionListItemDto>> List(long projectId, [FromQuery] ListQueryParameters list) =>
        Send(new ListKtSessionsQuery(projectId, list.ToRequest()));

    /// <summary>Creates a KT session (draft, or scheduled when <c>schedule=true</c>).</summary>
    [HttpPost("projects/{projectId:long}/kt-sessions")]
    [ProducesResponseType<IdResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IdResponse>> Create(long projectId, SaveKtSessionRequest r) =>
        Ok(new IdResponse(await Send(new SaveKtSessionCommand(projectId, null, r.Title, r.Agenda, r.StartUtc, r.EndUtc, r.HostUserId, r.ParticipantIds ?? [], r.Schedule))));

    /// <summary>Returns a KT session with participants, transcripts and summaries.</summary>
    [HttpGet("projects/{projectId:long}/kt-sessions/{sessionId:long}")]
    [ProducesResponseType<KtSessionDetailDto>(StatusCodes.Status200OK)]
    public Task<KtSessionDetailDto> Get(long projectId, long sessionId) => Send(new GetKtSessionQuery(projectId, sessionId));

    /// <summary>Updates a KT session.</summary>
    /// <response code="204">Saved.</response>
    [HttpPut("projects/{projectId:long}/kt-sessions/{sessionId:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Update(long projectId, long sessionId, SaveKtSessionRequest r)
    {
        await Send(new SaveKtSessionCommand(projectId, sessionId, r.Title, r.Agenda, r.StartUtc, r.EndUtc, r.HostUserId, r.ParticipantIds ?? [], r.Schedule));
        return NoContent();
    }

    /// <summary>Changes the session status: <c>schedule</c>, <c>complete</c> or <c>cancel</c>.</summary>
    /// <response code="204">Changed.</response>
    [HttpPost("projects/{projectId:long}/kt-sessions/{sessionId:long}/status")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Status(long projectId, long sessionId, ActionRequest r)
    {
        await Send(new ChangeKtSessionStatusCommand(projectId, sessionId, r.Action));
        return NoContent();
    }

    /// <summary>Records attendance: <c>Invited</c>, <c>Attended</c>, <c>Absent</c> or <c>Declined</c>.</summary>
    /// <response code="204">Saved.</response>
    [HttpPut("projects/{projectId:long}/kt-sessions/{sessionId:long}/attendance")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Attendance(long projectId, long sessionId, AttendanceRequest r)
    {
        await Send(new SetAttendanceCommand(projectId, sessionId, r.UserId, r.Status));
        return NoContent();
    }

    /// <summary>Saves a transcript revision (plain text, up to 2,000,000 characters).</summary>
    /// <remarks>The response lists detected sensitive content (secrets, personal data) that reviewers should check.</remarks>
    [HttpPost("projects/{projectId:long}/kt-sessions/{sessionId:long}/transcripts")]
    [RequestSizeLimit(8 * 1024 * 1024)]
    [ProducesResponseType<TranscriptSavedDto>(StatusCodes.Status200OK)]
    public Task<TranscriptSavedDto> SaveTranscript(long projectId, long sessionId, TranscriptRequest r) =>
        Send(new SaveTranscriptCommand(projectId, sessionId, r.Text));

    /// <summary>Returns transcript text and review status.</summary>
    [HttpGet("projects/{projectId:long}/transcripts/{transcriptId:long}")]
    [ProducesResponseType<TranscriptContentDto>(StatusCodes.Status200OK)]
    public Task<TranscriptContentDto> Transcript(long projectId, long transcriptId) => Send(new GetTranscriptQuery(projectId, transcriptId));

    /// <summary>Approves or rejects a transcript. Approval adds it to the knowledge base (ingestion job).</summary>
    [HttpPost("projects/{projectId:long}/transcripts/{transcriptId:long}/review")]
    [ProducesResponseType<JobIdResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<JobIdResponse>> ReviewTranscript(long projectId, long transcriptId, ReviewRequest r) =>
        Ok(new JobIdResponse(await Send(new ReviewTranscriptCommand(projectId, transcriptId, r.Approve))));

    /// <summary>Generates an AI summary of the session's transcript.</summary>
    /// <response code="202">Workflow started; follow it with the returned job id.</response>
    [HttpPost("projects/{projectId:long}/kt-sessions/{sessionId:long}/summary")]
    [ProducesResponseType<WorkflowStartedDto>(StatusCodes.Status202Accepted)]
    public async Task<ActionResult<WorkflowStartedDto>> Summarize(long projectId, long sessionId) =>
        Accepted(await Send(new GenerateKtSummaryCommand(projectId, sessionId)));
}

/// <summary>AI-generated documents (guides, summaries, technical docs) with human review.</summary>
[Tags("Artifacts")]
public sealed class ArtifactsController : ApiControllerBase
{
    /// <summary>Lists generated artifacts of a project.</summary>
    /// <remarks>Columns: <c>title, kind, revisionNo, status, createdUtc, reviewedUtc, publishedToKnowledgeBase</c>. Default sort: <c>-createdUtc</c>.</remarks>
    [HttpGet("projects/{projectId:long}/artifacts")]
    [ProducesResponseType<PagedResult<ArtifactListItemDto>>(StatusCodes.Status200OK)]
    public Task<PagedResult<ArtifactListItemDto>> List(long projectId, [FromQuery] ListQueryParameters list) =>
        Send(new ListArtifactsQuery(projectId, list.ToRequest()));

    /// <summary>Generates a new artifact from selected source documents.</summary>
    /// <remarks><c>kind</c>: <c>Guide</c>, <c>Summary</c> or <c>TechnicalDoc</c>.</remarks>
    /// <response code="202">Workflow started.</response>
    [HttpPost("projects/{projectId:long}/artifacts")]
    [ProducesResponseType<WorkflowStartedDto>(StatusCodes.Status202Accepted)]
    public async Task<ActionResult<WorkflowStartedDto>> Generate(long projectId, GenerateArtifactRequest r) =>
        Accepted(await Send(new GenerateArtifactCommand(projectId, r.Title, r.Kind, r.SourceDocumentIds, r.Instructions)));

    /// <summary>Returns an artifact with its Markdown content and sources.</summary>
    [HttpGet("projects/{projectId:long}/artifacts/{artifactId:long}")]
    [ProducesResponseType<ArtifactDetailDto>(StatusCodes.Status200OK)]
    public Task<ArtifactDetailDto> Get(long projectId, long artifactId) => Send(new GetArtifactQuery(projectId, artifactId));

    /// <summary>Approves or rejects an artifact draft.</summary>
    /// <response code="204">Reviewed.</response>
    [HttpPost("projects/{projectId:long}/artifacts/{artifactId:long}/review")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Review(long projectId, long artifactId, ReviewRequest r)
    {
        await Send(new ReviewArtifactCommand(projectId, artifactId, r.Approve, r.Comment));
        return NoContent();
    }

    /// <summary>Generates a new revision with extra instructions.</summary>
    /// <response code="202">Workflow started.</response>
    [HttpPost("projects/{projectId:long}/artifacts/{artifactId:long}/regenerate")]
    [ProducesResponseType<WorkflowStartedDto>(StatusCodes.Status202Accepted)]
    public async Task<ActionResult<WorkflowStartedDto>> Regenerate(long projectId, long artifactId, RegenerateRequest r) =>
        Accepted(await Send(new RegenerateArtifactCommand(projectId, artifactId, r.Instructions)));

    /// <summary>Publishes an approved artifact into the knowledge base.</summary>
    /// <response code="202">Ingestion job queued; returns its id.</response>
    [HttpPost("projects/{projectId:long}/artifacts/{artifactId:long}/publish")]
    [ProducesResponseType<IdResponse>(StatusCodes.Status202Accepted)]
    public async Task<ActionResult<IdResponse>> Publish(long projectId, long artifactId) =>
        Accepted(new IdResponse(await Send(new PublishArtifactCommand(projectId, artifactId))));

    /// <summary>Downloads an artifact as <c>docx</c> (default) or <c>md</c>.</summary>
    [HttpGet("projects/{projectId:long}/artifacts/{artifactId:long}/export")]
    [Produces("application/octet-stream")]
    [ProducesResponseType<FileContentResult>(StatusCodes.Status200OK, "application/octet-stream")]
    public async Task<IActionResult> Export(long projectId, long artifactId, [FromQuery] string format = "docx")
    {
        var file = await Send(new ExportArtifactQuery(projectId, artifactId, format));
        return File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>Returns an AI workflow run with every agent step (status, tokens, timing).</summary>
    [HttpGet("projects/{projectId:long}/workflows/{runId:long}")]
    [ProducesResponseType<WorkflowRunDto>(StatusCodes.Status200OK)]
    public Task<WorkflowRunDto> Workflow(long projectId, long runId) => Send(new GetWorkflowRunQuery(projectId, runId));
}

/// <summary>Background jobs (document ingestion, re-indexing, AI workflows).</summary>
[Tags("Jobs")]
public sealed class JobsController : ApiControllerBase
{
    /// <summary>Lists jobs I can see (all jobs for <c>jobs.operate</c>; otherwise jobs of my projects).</summary>
    /// <remarks>
    /// Columns: <c>id, projectId, kind, status, progressPercent, stage, attemptCount, errorCode, createdUtc, completedUtc</c>.
    /// Example: <c>filter=status:in:Failed|RetryScheduled&amp;sort=-createdUtc</c>.
    /// </remarks>
    /// <param name="list">Paging, sorting, search and filters.</param>
    /// <param name="projectId">Restrict to one project.</param>
    [HttpGet("jobs")]
    [ProducesResponseType<PagedResult<JobDto>>(StatusCodes.Status200OK)]
    public Task<PagedResult<JobDto>> List([FromQuery] ListQueryParameters list, [FromQuery] long? projectId) =>
        Send(new ListJobsQuery(projectId, list.ToRequest()));

    /// <summary>Returns a job with its progress, stage and error details.</summary>
    [HttpGet("jobs/{jobId:long}")]
    [ProducesResponseType<JobDetailDto>(StatusCodes.Status200OK)]
    public Task<JobDetailDto> Get(long jobId) => Send(new GetJobQuery(jobId));

    /// <summary>Retries a failed or cancelled job.</summary>
    /// <response code="204">Re-queued.</response>
    [HttpPost("jobs/{jobId:long}/retry")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Retry(long jobId)
    {
        await Send(new RetryJobCommand(jobId));
        return NoContent();
    }

    /// <summary>Requests cancellation of a pending or running job.</summary>
    /// <response code="204">Cancellation requested.</response>
    [HttpPost("jobs/{jobId:long}/cancel")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Cancel(long jobId)
    {
        await Send(new CancelJobCommand(jobId));
        return NoContent();
    }
}
