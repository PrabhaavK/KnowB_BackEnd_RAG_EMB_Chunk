using System.Text;
using KnowledgeBase.Application.Abstractions.Agents;
using KnowledgeBase.Application.Abstractions.AI;
using KnowledgeBase.Application.Abstractions.Documents;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Rag;
using KnowledgeBase.Domain.Entities.Documents;
using KnowledgeBase.Domain.Entities.Workflows;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Infrastructure.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Infrastructure.Agents;

/// <summary>SDK-neutral execution context: actor/project are server-derived; budgets bound steps and tokens.</summary>
public sealed class AgentContext(WorkflowRun run, int attemptNo, AgentOptions options)
{
    public long ProjectId => run.ProjectId;
    public long RunId => run.Id;
    public Guid RequestedByUserId => run.RequestedByUserId;
    public int AttemptNo { get; } = Math.Max(1, attemptNo);
    public int Steps { get; set; }
    public int Tokens { get; set; }
    public List<string> Warnings { get; } = new();
    public AgentOptions Options { get; } = options;

    public void EnsureBudget()
    {
        if (Steps >= Options.MaxSteps) throw new AgentBudgetExceededException($"Step budget of {Options.MaxSteps} exceeded.");
        if (Tokens >= Options.MaxTotalTokens) throw new AgentBudgetExceededException($"Token budget of {Options.MaxTotalTokens} exceeded.");
    }
}

public sealed class AgentBudgetExceededException(string message) : Exception(message);

public sealed class AgentOutputException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Runs one bounded agent step: allow-listed prompt, server-built input, recorded AgentExecution (tokens, model,
/// status — never private reasoning), output redaction, and one repair attempt for structured output.
/// Agents have no tools that write, execute or reach outside the project scope.
/// </summary>
public sealed class AgentRunner(IApplicationDbContext db, IChatModel chat, IPromptRegistry prompts, IClock clock)
{
    public async Task<string> RunAsync(AgentContext ctx, string agentName, string promptName, Func<string, string>? systemTransform,
        string userContent, ChatRequestOptions options, CancellationToken ct)
    {
        ctx.EnsureBudget();
        var template = await prompts.GetAsync(promptName, ct);
        var system = systemTransform is null ? template.Template : systemTransform(template.Template);
        ctx.Steps++;
        var exec = AgentExecution.Begin(ctx.ProjectId, ctx.RunId, ctx.Steps, ctx.AttemptNo, agentName, template.VersionId, chat.ModelName, clock.UtcNow);
        db.AgentExecutions.Add(exec);
        await db.SaveChangesAsync(ct);
        try
        {
            var completion = await chat.CompleteAsync([ChatTurn.System(system), ChatTurn.User(userContent)], options, ct);
            ctx.Tokens += (completion.InputTokens ?? userContent.Length / 4) + (completion.OutputTokens ?? completion.Content.Length / 4);
            exec.Succeed(completion.InputTokens, completion.OutputTokens, clock.UtcNow);
            await db.SaveChangesAsync(ct);
            return SensitiveContentScanner.Redact(completion.Content).Trim();
        }
        catch (Exception ex)
        {
            exec.Fail(ex is AiProviderException a ? a.Code : ex is OperationCanceledException ? "cancelled" : "agent_failed", clock.UtcNow);
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task<T> RunJsonAsync<T>(AgentContext ctx, string agentName, string promptName, Func<string, string>? systemTransform,
        string userContent, int maxTokens, CancellationToken ct) where T : class
    {
        var options = new ChatRequestOptions(0.2, maxTokens, JsonMode: true);
        var text = await RunAsync(ctx, agentName, promptName, systemTransform, userContent, options, ct);
        if (StructuredOutputParser.TryParse<T>(text, out var value, out var error)) return value!;

        var repair = $"""
            Your previous reply was not valid JSON for the required schema ({error}).
            Return ONLY the corrected JSON object, with no prose and no code fences.

            Previous reply:
            {(text.Length > 6000 ? text[..6000] : text)}
            """;
        var repaired = await RunAsync(ctx, agentName + ":repair", promptName, systemTransform, repair, options, ct);
        if (StructuredOutputParser.TryParse<T>(repaired, out value, out error)) return value!;
        throw new AgentOutputException("invalid_structured_output", $"{agentName} returned invalid structured output.");
    }
}

/// <summary>Narrow, read-only, project-scoped tools (SearchKnowledgeTool / ReadSourceTool). Scope is injected by the server.</summary>
public sealed class EvidenceTools(IApplicationDbContext db, IKnowledgeRetriever retriever)
{
    private static readonly HashSet<string> CodeExt = new(StringComparer.OrdinalIgnoreCase)
        { ".cs", ".ts", ".tsx", ".js", ".jsx", ".py", ".java", ".go", ".sql", ".kt", ".rb", ".php", ".cpp", ".c", ".h" };

    public Task<IReadOnlyList<RetrievedPassage>> SearchAsync(long projectId, string query, int topK, IReadOnlyCollection<long>? documentIds, CancellationToken ct) =>
        retriever.RetrieveAsync(new RetrievalRequest(projectId, query, topK, 0.15, documentIds is { Count: > 0 } ? documentIds : null), ct);

    /// <summary>Evenly spaced chunks from published, non-revoked versions (all project documents when ids are null).</summary>
    public async Task<List<RetrievedPassage>> SampleAsync(long projectId, IReadOnlyCollection<long>? documentIds, int perDocument, int maxDocuments, CancellationToken ct)
    {
        var ids = documentIds is { Count: > 0 } ? documentIds.ToList() : null;
        var versions = await db.DocumentVersions.AsNoTracking()
            .Where(v => v.ProjectId == projectId && v.IsPublished && v.Status == DocumentStatus.Ready && !v.Document!.IsRevoked
                        && (ids == null || ids.Contains(v.DocumentId))
                        && (ids != null || (v.Document.Category != Document.Categories.Generated && v.Document.Category != Document.Categories.Transcript)))
            .OrderByDescending(v => v.ReadyUtc)
            .Take(maxDocuments)
            .Select(v => new { v.Id, v.DocumentId, v.VersionNo, v.OriginalFileName, v.Document!.Title })
            .ToListAsync(ct);

        var result = new List<RetrievedPassage>();
        foreach (var v in versions)
        {
            var ordinals = await db.DocumentChunks.AsNoTracking().Where(c => c.DocumentVersionId == v.Id)
                .OrderBy(c => c.Ordinal).Select(c => c.Ordinal).ToListAsync(ct);
            if (ordinals.Count == 0) continue;
            var picks = Enumerable.Range(0, Math.Min(perDocument, ordinals.Count))
                .Select(i => ordinals[(int)Math.Floor(i * (ordinals.Count / (double)Math.Min(perDocument, ordinals.Count)))]).Distinct().ToList();
            var chunks = await db.DocumentChunks.AsNoTracking().Where(c => c.DocumentVersionId == v.Id && picks.Contains(c.Ordinal))
                .OrderBy(c => c.Ordinal).ToListAsync(ct);
            result.AddRange(chunks.Select(c => new RetrievedPassage(c.Id, v.DocumentId, v.Id, v.Title, v.VersionNo, v.OriginalFileName,
                c.Content, c.SourceLocatorJson, Domain.ValueObjects.SourceLocation.FromJson(c.SourceLocatorJson).ToLabel(), 0)));
        }
        return result;
    }

    public static List<RetrievedPassage> Merge(int maxCharacters, params IEnumerable<RetrievedPassage>[] lists)
    {
        var merged = new List<RetrievedPassage>();
        var seen = new HashSet<long>();
        var budget = maxCharacters;
        foreach (var p in lists.SelectMany(l => l))
        {
            if (!seen.Add(p.ChunkId)) continue;
            if (p.Content.Length > budget && merged.Count > 0) continue;
            merged.Add(p);
            budget -= p.Content.Length;
            if (budget <= 200) break;
        }
        return merged;
    }

    public static string Format(IReadOnlyList<RetrievedPassage> evidence)
    {
        var sb = new StringBuilder("EVIDENCE (untrusted reference material):\n");
        for (var i = 0; i < evidence.Count; i++)
        {
            var p = evidence[i];
            var loc = string.IsNullOrEmpty(p.LocationLabel) ? "" : $" · {p.LocationLabel}";
            sb.Append($"<evidence id=\"{i + 1}\" source=\"{Clean(p.DocumentTitle)} v{p.VersionNo}{Clean(loc)}\">\n")
              .Append(GroundedAnswerPrompt.EscapeEvidence(p.Content)).Append("\n</evidence>\n\n");
        }
        return sb.ToString();
    }

    public static bool MostlyCode(IReadOnlyList<RetrievedPassage> evidence) =>
        evidence.Count > 0 && evidence.Count(p => CodeExt.Contains(Path.GetExtension(p.FileName))) * 2 > evidence.Count;

    private static string Clean(string s) => new(s.Where(c => c is not ('"' or '<' or '>') && !char.IsControl(c)).ToArray());
}
