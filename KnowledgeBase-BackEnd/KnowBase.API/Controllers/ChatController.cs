using System.Text.Json;
using KnowBase.API.Contracts;
using KnowBase.API.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Features.Chat;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace KnowBase.API.Controllers;

/// <summary>Grounded AI chat over a project's knowledge base. Conversations are private to their owner.</summary>
[Tags("Chat")]
public sealed class ChatController : ApiControllerBase
{
    /// <summary>Lists my conversations in a project.</summary>
    /// <remarks>Columns: <c>title, isArchived, createdUtc, updatedUtc, messageCount</c>. Default sort: <c>-updatedUtc</c>.</remarks>
    [HttpGet("projects/{projectId:long}/conversations")]
    [ProducesResponseType<PagedResult<ConversationDto>>(StatusCodes.Status200OK)]
    public Task<PagedResult<ConversationDto>> List(long projectId, [FromQuery] ListQueryParameters list, [FromQuery] bool includeArchived = false) =>
        Send(new ListConversationsQuery(projectId, list.ToRequest(), includeArchived));

    /// <summary>Starts an empty conversation.</summary>
    [HttpPost("projects/{projectId:long}/conversations")]
    [ProducesResponseType<IdResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IdResponse>> Start(long projectId, StartConversationRequest r) =>
        Ok(new IdResponse(await Send(new StartConversationCommand(projectId, r.Title))));

    /// <summary>Renames or archives a conversation.</summary>
    /// <response code="204">Saved.</response>
    [HttpPatch("projects/{projectId:long}/conversations/{conversationId:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Update(long projectId, long conversationId, UpdateConversationRequest r)
    {
        await Send(new UpdateConversationCommand(projectId, conversationId, r.Title, r.Archive));
        return NoContent();
    }

    /// <summary>Returns all messages of a conversation, with citations.</summary>
    [HttpGet("projects/{projectId:long}/conversations/{conversationId:long}/messages")]
    [ProducesResponseType<IReadOnlyList<MessageDto>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<MessageDto>> Messages(long projectId, long conversationId) =>
        Send(new GetConversationMessagesQuery(projectId, conversationId));

    /// <summary>Asks a question and streams the grounded answer.</summary>
    /// <remarks>
    /// Response: <c>application/x-ndjson</c>, one JSON event per line:
    /// <list type="bullet">
    /// <item><c>meta</c> — conversation and message ids.</item>
    /// <item><c>status</c> — progress text ("Searching project knowledge…").</item>
    /// <item><c>delta</c> — provisional answer text.</item>
    /// <item><c>final</c> — the validated, persisted message with citations.</item>
    /// <item><c>error</c> — <c>code</c> and a user-safe <c>text</c> (e.g. <c>ai_auth</c>, <c>ai_rate_limited</c>).</item>
    /// </list>
    /// Omit <c>conversationId</c> to start a new conversation. Closing the connection stops generation.
    /// Swagger UI shows the whole stream only after it completes.
    /// </remarks>
    [HttpPost("projects/{projectId:long}/chat")]
    [EnableRateLimiting(Policies.ChatRateLimit)]
    [Produces("application/x-ndjson")]
    [ProducesResponseType<ChatStreamEvent>(StatusCodes.Status200OK, "application/x-ndjson")]
    public async Task Ask(long projectId, AskRequest r)
    {
        var ct = HttpContext.RequestAborted;
        var stream = await Dispatcher.Send(new AskQuestionCommand(projectId, r.ConversationId, r.Question), ct);

        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "application/x-ndjson; charset=utf-8";
        Response.Headers.CacheControl = "no-cache, no-transform";
        Response.Headers["X-Accel-Buffering"] = "no";

        await foreach (var evt in stream.Events.WithCancellation(ct))
        {
            await Response.WriteAsync(JsonSerializer.Serialize(evt, Json.Options) + "\n", ct);
            await Response.Body.FlushAsync(ct);
        }
    }
}
