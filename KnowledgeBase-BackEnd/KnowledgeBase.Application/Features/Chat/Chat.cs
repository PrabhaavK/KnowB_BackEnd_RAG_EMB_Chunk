using System.Runtime.CompilerServices;
using System.Text;
using KnowledgeBase.Application.Abstractions.Agents;
using KnowledgeBase.Application.Abstractions.AI;
using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Rag;
using KnowledgeBase.Application.Security;
using KnowledgeBase.Application.Services;
using KnowledgeBase.Domain.Entities.Chat;
using KnowledgeBase.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Application.Features.Chat;

// ───────────── DTOs ─────────────

public sealed record ConversationDto(long Id, string Title, bool IsArchived, DateTime CreatedUtc, DateTime UpdatedUtc, int MessageCount);

public sealed record MessageDto(long Id, int SequenceNo, string Role, string Status, string Content, string? ModelName,
    DateTime CreatedUtc, IReadOnlyList<CitationDto> Citations, bool Grounded);

/// <summary>Stream envelope: meta → status* → delta* (provisional) → final (validated) | error.</summary>
public sealed record ChatStreamEvent(string Type, string? Text = null, long? ConversationId = null, long? MessageId = null,
    MessageDto? Message = null, string? Code = null, string? ConversationTitle = null);

public sealed record ChatStream(long ConversationId, long UserMessageId, long AssistantMessageId, IAsyncEnumerable<ChatStreamEvent> Events);

// ───────────── Queries ─────────────

public sealed record ListConversationsQuery(long ProjectId, ListRequest List, bool IncludeArchived = false) : IQuery<PagedResult<ConversationDto>>, IProjectScoped;

internal sealed class ConversationRow
{
    public long Id { get; init; }
    public string Title { get; init; } = "";
    public bool IsArchived { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime UpdatedUtc { get; init; }
    public int MessageCount { get; init; }
}

internal sealed class ListConversationsHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user)
    : IQueryHandler<ListConversationsQuery, PagedResult<ConversationDto>>
{
    internal static readonly ListSpec<ConversationRow> Spec = new ListSpec<ConversationRow>()
        .Column("title", x => x.Title).Column("isArchived", x => x.IsArchived).Column("createdUtc", x => x.CreatedUtc)
        .Column("updatedUtc", x => x.UpdatedUtc).Column("messageCount", x => x.MessageCount)
        .Searchable(x => x.Title)
        .DefaultSort("-updatedUtc");

    public async Task<PagedResult<ConversationDto>> Handle(ListConversationsQuery q, CancellationToken ct)
    {
        await access.EnsureAsync(q.ProjectId, ProjectPermission.Chat, ct);
        var uid = user.UserId;
        var query = db.Conversations.AsNoTracking()
            .Where(c => c.ProjectId == q.ProjectId && c.OwnerUserId == uid && (q.IncludeArchived || !c.IsArchived))
            .Select(c => new ConversationRow
            {
                Id = c.Id, Title = c.Title, IsArchived = c.IsArchived, CreatedUtc = c.CreatedUtc, UpdatedUtc = c.UpdatedUtc,
                MessageCount = db.Messages.Count(m => m.ConversationId == c.Id)
            });
        var page = await Spec.ToPageAsync(query, q.List, ct);
        return page.Map(c => new ConversationDto(c.Id, c.Title, c.IsArchived, c.CreatedUtc, c.UpdatedUtc, c.MessageCount));
    }
}

public sealed record GetConversationMessagesQuery(long ProjectId, long ConversationId) : IQuery<IReadOnlyList<MessageDto>>, IProjectScoped;

internal sealed class GetConversationMessagesHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, CitationBuilder citations)
    : IQueryHandler<GetConversationMessagesQuery, IReadOnlyList<MessageDto>>
{
    public async Task<IReadOnlyList<MessageDto>> Handle(GetConversationMessagesQuery q, CancellationToken ct)
    {
        await access.EnsureAsync(q.ProjectId, ProjectPermission.Chat, ct);
        var conv = await db.Conversations.AsNoTracking().FirstOrDefaultAsync(c => c.Id == q.ConversationId && c.ProjectId == q.ProjectId, ct)
                   ?? throw new NotFoundException("Conversation not found.");
        if (conv.OwnerUserId != user.UserId) throw new NotFoundException("Conversation not found.");

        var messages = await db.Messages.AsNoTracking().Include(m => m.Citations)
            .Where(m => m.ConversationId == q.ConversationId && m.ProjectId == q.ProjectId)
            .OrderBy(m => m.SequenceNo).ToListAsync(ct);

        var refs = messages.SelectMany(m => m.Citations.Select(c => (c.Ordinal, c.ChunkId, c.RelevanceScore)));
        var resolved = await citations.BuildAsync(q.ProjectId, refs, ct);
        return messages.Select(m => ChatMapping.ToDto(m, resolved)).ToList();
    }
}

internal static class ChatMapping
{
    public static MessageDto ToDto(Message m, IReadOnlyDictionary<long, CitationDto> resolved)
    {
        var cites = m.Citations.OrderBy(c => c.Ordinal)
            .Select(c => resolved.TryGetValue(c.ChunkId, out var dto) ? dto with { Ordinal = c.Ordinal, Score = c.RelevanceScore } : null)
            .Where(c => c is not null).Cast<CitationDto>().ToList();
        return new MessageDto(m.Id, m.SequenceNo, m.Role.ToString(), m.Status.ToString(), m.Content, m.ModelName, m.CreatedUtc,
            cites, m.Role == MessageRole.User || cites.Count > 0);
    }
}

// ───────────── Commands ─────────────

public sealed record StartConversationCommand(long ProjectId, string? Title) : ICommand<long>, IProjectScoped;

internal sealed class StartConversationHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IClock clock)
    : ICommandHandler<StartConversationCommand, long>
{
    public async Task<long> Handle(StartConversationCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.Chat, ct);
        var conv = Conversation.Start(c.ProjectId, user.UserId, c.Title, clock.UtcNow);
        db.Conversations.Add(conv);
        await db.SaveChangesAsync(ct);
        return conv.Id;
    }
}

public sealed record UpdateConversationCommand(long ProjectId, long ConversationId, string? Title, bool? Archive) : ICommand<Unit>, IProjectScoped;

internal sealed class UpdateConversationHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IClock clock)
    : ICommandHandler<UpdateConversationCommand, Unit>
{
    public async Task<Unit> Handle(UpdateConversationCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.Chat, ct);
        var conv = await db.Conversations.FirstOrDefaultAsync(x => x.Id == c.ConversationId && x.ProjectId == c.ProjectId, ct)
                   ?? throw new NotFoundException("Conversation not found.");
        if (conv.OwnerUserId != user.UserId) throw new NotFoundException("Conversation not found.");
        if (!string.IsNullOrWhiteSpace(c.Title)) conv.Rename(c.Title, clock.UtcNow);
        if (c.Archive == true) conv.Archive(clock.UtcNow);
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record AskQuestionCommand(long ProjectId, long? ConversationId, string Question) : ICommand<ChatStream>, IProjectScoped;

internal sealed class AskQuestionValidator : IValidator<AskQuestionCommand>
{
    public IEnumerable<(string Field, string Message)> Validate(AskQuestionCommand c)
    {
        if (string.IsNullOrWhiteSpace(c.Question)) yield return ("question", "Question is required.");
        else if (c.Question.Length > 4000) yield return ("question", "Question must be at most 4000 characters.");
    }
}

/// <summary>
/// Persists the user message and a Pending assistant message, then streams provisional deltas. The final
/// answer is persisted only after citation validation and a fresh authorization check. A cancelled stream
/// is never stored as a completed answer.
/// </summary>
internal sealed class AskQuestionHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IClock clock,
    IKnowledgeRetriever retriever, IChatModel chat, IPromptRegistry prompts, CitationBuilder citationBuilder,
    IOptions<RetrievalOptions> retrievalOptions, ILogger<AskQuestionHandler> logger)
    : ICommandHandler<AskQuestionCommand, ChatStream>
{
    public async Task<ChatStream> Handle(AskQuestionCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.Chat, ct);
        var now = clock.UtcNow;
        var requestId = Guid.NewGuid();

        Conversation conv;
        if (c.ConversationId is { } cid)
        {
            conv = await db.Conversations.FirstOrDefaultAsync(x => x.Id == cid && x.ProjectId == c.ProjectId, ct)
                   ?? throw new NotFoundException("Conversation not found.");
            if (conv.OwnerUserId != user.UserId) throw new NotFoundException("Conversation not found.");
        }
        else
        {
            conv = Conversation.Start(c.ProjectId, user.UserId, null, now);
            db.Conversations.Add(conv);
            await db.SaveChangesAsync(ct);
        }

        var history = await db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == conv.Id && m.Status == MessageStatus.Completed)
            .OrderByDescending(m => m.SequenceNo).Take(retrievalOptions.Value.HistoryTurns)
            .Select(m => new { m.Role, m.Content, m.SequenceNo }).ToListAsync(ct);
        var maxSeq = await db.Messages.Where(m => m.ConversationId == conv.Id).MaxAsync(m => (int?)m.SequenceNo, ct) ?? 0;

        conv.Touch(now);
        conv.AutoTitle(c.Question);
        var userMsg = Message.User(c.ProjectId, conv.Id, maxSeq + 1, c.Question.Trim(), requestId, now);
        var assistant = Message.PendingAssistant(c.ProjectId, conv.Id, maxSeq + 2, requestId, chat.ModelName, now);
        db.Messages.Add(userMsg);
        db.Messages.Add(assistant);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { throw new ConflictException("Another message is being sent in this conversation. Retry in a moment."); }

        var turns = history.OrderBy(h => h.SequenceNo)
            .Select(h => h.Role == MessageRole.User ? ChatTurn.User(h.Content) : ChatTurn.Assistant(h.Content)).ToList();
        var previousQuestion = history.Where(h => h.Role == MessageRole.User).OrderByDescending(h => h.SequenceNo).Select(h => h.Content).FirstOrDefault();

        return new ChatStream(conv.Id, userMsg.Id, assistant.Id,
            RunAsync(c, conv, assistant, turns, previousQuestion, ct));
    }

    private async IAsyncEnumerable<ChatStreamEvent> RunAsync(AskQuestionCommand c, Conversation conv, Message assistant,
        IReadOnlyList<ChatTurn> history, string? previousQuestion, [EnumeratorCancellation] CancellationToken ct)
    {
        var finalized = false;
        var answer = new StringBuilder();
        try
        {
            yield return new ChatStreamEvent("meta", ConversationId: conv.Id, MessageId: assistant.Id, ConversationTitle: conv.Title);
            yield return new ChatStreamEvent("status", Text: "Searching project knowledge…");

            var opts = retrievalOptions.Value;
            IReadOnlyList<RetrievedPassage> passages = [];
            string? failure = null;
            try
            {
                passages = await retriever.RetrieveAsync(new RetrievalRequest(c.ProjectId,
                    GroundedAnswerPrompt.RetrievalQuery(c.Question, previousQuestion), opts.TopK, opts.MinScore), ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (AiProviderException ex) { failure = ex.Code; logger.LogWarning(ex, "Retrieval failed: {Code} {Detail}", ex.Code, ex.Message); }

            if (failure is not null)
            {
                await FinalizeFailureAsync(assistant, "The knowledge service is temporarily unavailable. Please retry.");
                finalized = true;
                yield return new ChatStreamEvent("error", Text: "The knowledge service is temporarily unavailable. Please retry.", Code: failure);
                yield break;
            }

            if (passages.Count == 0)
            {
                var abstain = await CompleteAsync(c.ProjectId, conv, assistant, GroundedAnswerPrompt.AbstainText, [], []);
                finalized = true;
                yield return new ChatStreamEvent("final", Message: abstain, ConversationId: conv.Id);
                yield break;
            }

            yield return new ChatStreamEvent("status", Text: $"Found {passages.Count} relevant passages. Generating answer…");

            var template = await prompts.GetAsync(PromptNames.GroundedAnswer, ct);
            var projectName = await db.Projects.Where(p => p.Id == c.ProjectId).Select(p => p.Name).FirstAsync(ct);
            var messages = GroundedAnswerPrompt.Build(template.Template, projectName, c.Question, passages, history, opts.MaxContextCharacters);

            await using (var stream = chat.StreamAsync(messages, new ChatRequestOptions(0.1, 1200), ct).GetAsyncEnumerator(ct))
            {
                while (true)
                {
                    string? delta = null;
                    bool hasNext;
                    try
                    {
                        hasNext = await stream.MoveNextAsync();
                        if (hasNext) delta = stream.Current;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (AiProviderException ex)
                    {
                        failure = ex.Code;
                        logger.LogWarning(ex, "Generation failed: {Code} {Detail}", ex.Code, ex.Message);
                        hasNext = false;
                    }
                    if (!hasNext) break;
                    if (string.IsNullOrEmpty(delta)) continue;
                    answer.Append(delta);
                    yield return new ChatStreamEvent("delta", Text: delta);
                }
            }

            if (failure is not null)
            {
                var reason = ChatFailureText.For(failure);
                await FinalizeFailureAsync(assistant, reason);
                finalized = true;
                yield return new ChatStreamEvent("error", Text: reason, Code: failure);
                yield break;
            }

            // Strict revocation: recheck membership before releasing the validated answer.
            if (await access.TryGetAsync(c.ProjectId, user.UserId, CancellationToken.None) is null)
            {
                await FinalizeFailureAsync(assistant, "Access to this project was revoked.");
                finalized = true;
                yield return new ChatStreamEvent("error", Text: "Access to this project was revoked.", Code: "forbidden");
                yield break;
            }

            var validated = CitationValidator.Validate(SensitiveContentScanner.Redact(answer.ToString()), passages.Count);
            var used = validated.UsedEvidenceIndexes.Select(i => passages[i - 1]).ToList();
            var dto = await CompleteAsync(c.ProjectId, conv, assistant, validated.Text, used,
                used.Select(p => (decimal?)Math.Round((decimal)p.Score, 6)).ToList());
            finalized = true;
            yield return new ChatStreamEvent("final", Message: dto, ConversationId: conv.Id);
        }
        finally
        {
            if (!finalized)
            {
                // Client disconnected / stopped: keep partial text for history but never mark it Completed.
                try
                {
                    assistant.Cancel(answer.Length == 0 ? "(stopped)" : answer + "\n\n_(stopped)_");
                    await db.SaveChangesAsync(CancellationToken.None);
                }
                catch (Exception ex) { logger.LogDebug(ex, "Could not persist cancelled message"); }
            }
        }
    }

    private async Task<MessageDto> CompleteAsync(long projectId, Conversation conv, Message assistant, string text,
        IReadOnlyList<RetrievedPassage> used, IReadOnlyList<decimal?> scores)
    {
        var refs = used.Select((p, i) => (p.ChunkId, scores.Count > i ? scores[i] : null)).ToList();
        assistant.Complete(text, refs, clock.UtcNow);
        conv.Touch(clock.UtcNow);
        await db.SaveChangesAsync(CancellationToken.None);
        var resolved = await citationBuilder.BuildAsync(projectId, assistant.Citations.Select(x => (x.Ordinal, x.ChunkId, x.RelevanceScore)), CancellationToken.None);
        return ChatMapping.ToDto(assistant, resolved);
    }

    private async Task FinalizeFailureAsync(Message assistant, string safeMessage)
    {
        assistant.Fail(safeMessage);
        await db.SaveChangesAsync(CancellationToken.None);
    }
}

/// <summary>User-safe explanations for AI provider failure codes (no secrets, actionable for admins).</summary>
public static class ChatFailureText
{
    public static string For(string code) => code switch
    {
        "ai_not_configured" => "The AI model is not configured. An administrator must set Ai:Chat:ApiKey.",
        "ai_auth" => "The AI provider rejected the API key. An administrator must update Ai:Chat:ApiKey.",
        "ai_model_not_found" => "The configured AI model does not exist at the provider. Check Ai:Chat:Model.",
        "ai_rate_limited" => "The AI provider rate limit was reached. Wait a minute and retry.",
        "ai_context_too_long" => "The question and evidence were too long for the model. Ask a narrower question.",
        "ai_timeout" => "The AI model did not respond in time. Please retry.",
        "ai_unreachable" => "The AI provider cannot be reached from the server (network or proxy).",
        _ => "The AI model is temporarily unavailable. Please retry."
    };
}

public static class PromptNames
{
    public const string GroundedAnswer = "grounded-answer";
    public const string KtSummary = "kt-summary";
    public const string Documentation = "documentation";
    public const string CodeAnalysis = "code-analysis";
    public const string Onboarding = "onboarding";
    public const string Assessment = "assessment";
    public const string GapAnalysis = "gap-analysis";
    public const string Validation = "validation";
}
