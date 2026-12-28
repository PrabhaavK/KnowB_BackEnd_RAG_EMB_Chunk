using KnowBase.API.Contracts;
using KnowBase.API.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Features.Documents;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace KnowBase.API.Controllers;

/// <summary>
/// Project knowledge documents. Uploads are processed asynchronously (extract → redact secrets → chunk → embed → index);
/// follow progress with <c>GET /jobs/{jobId}</c> or the SignalR <c>jobUpdated</c> event.
/// </summary>
[Tags("Documents")]
public sealed class DocumentsController : ApiControllerBase
{
    private const long MaxRequestBytes = 30L * 1024 * 1024;

    /// <summary>Lists documents of a project.</summary>
    /// <remarks>
    /// Columns: <c>title, category, status, isRevoked, latestVersionNo, publishedVersionNo, fileName, mimeType, byteLength, updatedUtc, chunkCount</c>.
    /// Search matches title, file name, description and category. Revoked documents are hidden unless
    /// <c>filter=isRevoked:eq:true</c> (or <c>filter=status:eq:Revoked</c>) is given. Default sort: <c>-updatedUtc</c>.
    /// </remarks>
    [HttpGet("projects/{projectId:long}/documents")]
    [ProducesResponseType<PagedResult<DocumentListItemDto>>(StatusCodes.Status200OK)]
    public Task<PagedResult<DocumentListItemDto>> List(long projectId, [FromQuery] ListQueryParameters list) =>
        Send(new ListDocumentsQuery(projectId, list.ToRequest()));

    /// <summary>Uploads a new document (multipart/form-data).</summary>
    /// <remarks>Supported: PDF, DOCX, TXT, MD, CSV and common source-code files, up to 25 MB. Returns the ids of the document, version and ingestion job.</remarks>
    /// <param name="projectId">Project id.</param>
    /// <param name="file">The file.</param>
    /// <param name="title">Title (defaults to the file name).</param>
    /// <param name="category">Category, e.g. General, Runbook, SourceCode.</param>
    /// <param name="description">Optional description.</param>
    /// <response code="202">Accepted; processing continues in the background.</response>
    /// <response code="422">Unsupported or unsafe file.</response>
    [HttpPost("projects/{projectId:long}/documents")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
    [EnableRateLimiting(Policies.UploadRateLimit)]
    [ProducesResponseType<UploadAcceptedDto>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    public async Task<ActionResult<UploadAcceptedDto>> Upload(long projectId, IFormFile file, [FromForm] string? title,
        [FromForm] string? category, [FromForm] string? description)
    {
        await using var stream = file.OpenReadStream();
        var result = await Send(new UploadDocumentCommand(projectId, null, title, category, description, file.FileName, stream, file.Length));
        return Accepted($"/api/v1/jobs/{result.JobId}", result);
    }

    /// <summary>Uploads a new version of an existing document.</summary>
    /// <response code="202">Accepted; the new version is published when processing succeeds.</response>
    [HttpPost("projects/{projectId:long}/documents/{documentId:long}/versions")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
    [EnableRateLimiting(Policies.UploadRateLimit)]
    [ProducesResponseType<UploadAcceptedDto>(StatusCodes.Status202Accepted)]
    public async Task<ActionResult<UploadAcceptedDto>> UploadVersion(long projectId, long documentId, IFormFile file)
    {
        await using var stream = file.OpenReadStream();
        var result = await Send(new UploadDocumentCommand(projectId, documentId, null, null, null, file.FileName, stream, file.Length));
        return Accepted($"/api/v1/jobs/{result.JobId}", result);
    }

    /// <summary>Returns a document with all its versions and processing status.</summary>
    /// <response code="404">Not found in this project.</response>
    [HttpGet("projects/{projectId:long}/documents/{documentId:long}")]
    [ProducesResponseType<DocumentDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public Task<DocumentDetailDto> Get(long projectId, long documentId) => Send(new GetDocumentQuery(projectId, documentId));

    /// <summary>Updates title, category and description.</summary>
    /// <response code="204">Saved.</response>
    [HttpPut("projects/{projectId:long}/documents/{documentId:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Update(long projectId, long documentId, UpdateDocumentRequest r)
    {
        await Send(new UpdateDocumentCommand(projectId, documentId, r.Title, r.Category, r.Description));
        return NoContent();
    }

    /// <summary>Re-runs chunking and embedding for the published version.</summary>
    /// <response code="202">Accepted; returns the job id.</response>
    [HttpPost("projects/{projectId:long}/documents/{documentId:long}/reindex")]
    [ProducesResponseType<IdResponse>(StatusCodes.Status202Accepted)]
    public async Task<ActionResult<IdResponse>> Reindex(long projectId, long documentId) =>
        Accepted(new IdResponse(await Send(new ReindexDocumentCommand(projectId, documentId))));

    /// <summary>Makes a Ready version the one used for search and chat.</summary>
    /// <response code="204">Published.</response>
    [HttpPost("projects/{projectId:long}/documents/{documentId:long}/versions/{versionId:long}/publish")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Publish(long projectId, long documentId, long versionId)
    {
        await Send(new PublishDocumentVersionCommand(projectId, documentId, versionId));
        return NoContent();
    }

    /// <summary>Revokes a document. It disappears from search and chat immediately; vectors are removed in the background.</summary>
    /// <response code="204">Revoked.</response>
    [HttpDelete("projects/{projectId:long}/documents/{documentId:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Revoke(long projectId, long documentId)
    {
        await Send(new RevokeDocumentCommand(projectId, documentId));
        return NoContent();
    }

    /// <summary>Streams the original file (authorized; never a public static path).</summary>
    /// <param name="projectId">Project id.</param>
    /// <param name="documentId">Document id.</param>
    /// <param name="versionId">Specific version (defaults to the published one).</param>
    /// <param name="download">Force <c>Content-Disposition: attachment</c>.</param>
    [HttpGet("projects/{projectId:long}/documents/{documentId:long}/source")]
    [Produces("application/octet-stream")]
    [ProducesResponseType<FileStreamResult>(StatusCodes.Status200OK, "application/octet-stream")]
    public async Task<IActionResult> Source(long projectId, long documentId, [FromQuery] long? versionId, [FromQuery] bool download = false)
    {
        var file = await Send(new GetDocumentSourceQuery(projectId, documentId, versionId));
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Content-Security-Policy"] = "sandbox; default-src 'none'";
        var inlineSafe = file.MimeType is "application/pdf" or "text/plain" or "text/markdown" or "text/csv";
        return download || !inlineSafe
            ? File(file.Content, file.MimeType, file.FileName)
            : File(file.Content, file.MimeType == "text/markdown" ? "text/plain; charset=utf-8" : file.MimeType, enableRangeProcessing: true);
    }

    /// <summary>Lists the indexed chunks of a document version.</summary>
    /// <remarks>Columns: <c>ordinal, tokenCount</c>. Search matches chunk text. Default sort: <c>ordinal</c>.</remarks>
    [HttpGet("projects/{projectId:long}/versions/{versionId:long}/chunks")]
    [ProducesResponseType<PagedResult<ChunkDto>>(StatusCodes.Status200OK)]
    public Task<PagedResult<ChunkDto>> Chunks(long projectId, long versionId, [FromQuery] ListQueryParameters list) =>
        Send(new ListVersionChunksQuery(projectId, versionId, list.ToRequest()));

    /// <summary>Citation viewer: chunk text, document version and location, re-checked against current access.</summary>
    [HttpGet("projects/{projectId:long}/chunks/{chunkId:long}")]
    [ProducesResponseType<ChunkSourceDto>(StatusCodes.Status200OK)]
    public Task<ChunkSourceDto> Chunk(long projectId, long chunkId) => Send(new GetChunkSourceQuery(projectId, chunkId));
}
