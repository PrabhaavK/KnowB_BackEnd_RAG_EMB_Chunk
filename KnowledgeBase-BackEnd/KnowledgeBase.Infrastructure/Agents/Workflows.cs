using System.Text;
using KnowledgeBase.Application.Abstractions.AI;
using KnowledgeBase.Application.Abstractions.Documents;
using KnowledgeBase.Application.Abstractions.Indexing;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Features.Artifacts;
using KnowledgeBase.Application.Features.Chat;
using KnowledgeBase.Application.Features.Workflows;
using KnowledgeBase.Application.Rag;
using KnowledgeBase.Application.Services;
using KnowledgeBase.Domain.Entities.Assessments;
using KnowledgeBase.Domain.Entities.Documents;
using KnowledgeBase.Domain.Entities.Onboarding;
using KnowledgeBase.Domain.Entities.Workflows;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Infrastructure.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Infrastructure.Agents;

/// <summary>Explicit, ordered, sequential workflow with typed output.</summary>
public interface IAgentWorkflow
{
    WorkflowKind Kind { get; }
    Task<WorkflowResult> ExecuteAsync(WorkflowRun run, AgentContext ctx, IJobProgressReporter progress, CancellationToken ct);
}

/// <summary>Shared persistence for drafts produced by agents (never self-approved).</summary>
public sealed class ArtifactWriter(IApplicationDbContext db, TextDocumentWriter writer, IClock clock)
{
    public async Task<GeneratedArtifact> SaveDraftAsync(WorkflowRun run, string title, ArtifactKind kind, int revisionNo,
        string markdown, IReadOnlyList<RetrievedPassage> evidence, CancellationToken ct)
    {
        var validated = CitationValidator.Validate(markdown, evidence.Count);
        var sources = validated.UsedEvidenceIndexes
            .Select((evidenceIndex, i) => new ArtifactContent.SourceRef(i + 1, evidence[evidenceIndex - 1].ChunkId, evidence[evidenceIndex - 1].Score))
            .ToList();
        var stored = ArtifactContent.Compose(validated.Text, sources);
        var slug = new string(title.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        if (slug.Length > 60) slug = slug[..60];

        await using var tx = await db.BeginTransactionAsync(ct);
        var (_, version) = await writer.CreateAsync(run.ProjectId, title, Document.Categories.Generated, $"{slug}-r{revisionNo}.md", stored,
            run.RequestedByUserId, clock.UtcNow, ct);
        await db.SaveChangesAsync(ct);
        var artifact = GeneratedArtifact.Draft(run.ProjectId, run.Id, title, kind, revisionNo, version.Id);
        db.GeneratedArtifacts.Add(artifact);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return artifact;
    }

    public static IEnumerable<string> CitationWarnings(string markdown, int evidenceCount)
    {
        var result = CitationValidator.Validate(markdown, evidenceCount);
        if (result.InvalidMarkers > 0) yield return $"{result.InvalidMarkers} citation marker(s) referenced non-existent sources and were removed.";
        var paragraphs = markdown.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.TrimStart().StartsWith('#') && !p.TrimStart().StartsWith("```") && p.Trim().Length > 120).ToList();
        var uncited = paragraphs.Count(p => !p.Contains('['));
        if (uncited > 0) yield return $"{uncited} substantial paragraph(s) have no citation — verify them against the sources.";
        if (!result.IsGrounded) yield return "The draft contains no validated citations.";
    }
}

internal static class ValidationStep
{
    public sealed record ValidationResult(List<Unsupported>? Unsupported);
    public sealed record Unsupported(string? Claim, string? Reason);

    public static async Task RunAsync(AgentRunner runner, AgentContext ctx, string draft, IReadOnlyList<RetrievedPassage> evidence, CancellationToken ct)
    {
        foreach (var w in ArtifactWriter.CitationWarnings(draft, evidence.Count)) ctx.Warnings.Add(w);
        if (!ctx.Options.LlmValidation) return;
        try
        {
            var review = await runner.RunJsonAsync<ValidationResult>(ctx, "ValidationAgent", PromptNames.Validation, null,
                $"{EvidenceTools.Format(evidence)}\nDRAFT TO REVIEW:\n{draft}", 800, ct);
            foreach (var u in review.Unsupported?.Take(5) ?? [])
                if (!string.IsNullOrWhiteSpace(u.Claim))
                    ctx.Warnings.Add($"Possibly unsupported: \"{Trim(u.Claim, 160)}\" — {Trim(u.Reason ?? "not found in sources", 200)}");
        }
        catch (Exception ex) when (ex is AgentOutputException or AgentBudgetExceededException or AiProviderException)
        {
            ctx.Warnings.Add("Automated validation could not complete; review citations manually.");
        }
    }

    private static string Trim(string s, int max) => s.Length > max ? s[..max] + "…" : s;
}

// ───────────── Documentation (technical doc / guide / summary from selected sources) ─────────────

public sealed class DocumentationWorkflow(AgentRunner runner, EvidenceTools tools, ArtifactWriter artifacts, IOptions<AgentOptions> options) : IAgentWorkflow
{
    public WorkflowKind Kind => WorkflowKind.TechnicalDoc;

    public async Task<WorkflowResult> ExecuteAsync(WorkflowRun run, AgentContext ctx, IJobProgressReporter progress, CancellationToken ct)
    {
        var input = Json.Deserialize<DocumentationInput>(run.InputJson) ?? throw new UnsupportedDocumentException("bad_input", "Invalid workflow input.");
        await progress.ReportAsync(10, "KnowledgeAgent: collecting evidence", ct);
        var perDoc = Math.Max(2, 14 / Math.Max(1, input.SourceDocumentIds.Count));
        var sampled = await tools.SampleAsync(run.ProjectId, input.SourceDocumentIds, perDoc, 25, ct);
        var searched = await tools.SearchAsync(run.ProjectId, string.IsNullOrWhiteSpace(input.Instructions) ? input.Title : $"{input.Title}\n{input.Instructions}", 8, input.SourceDocumentIds, ct);
        var evidence = EvidenceTools.Merge(options.Value.MaxEvidenceCharacters, searched, sampled);
        if (evidence.Count == 0) throw new UnsupportedDocumentException("no_evidence", "The selected sources have no indexed content.");

        var code = EvidenceTools.MostlyCode(evidence);
        var kindLabel = input.Kind switch { ArtifactKind.Guide => "onboarding guide", ArtifactKind.Summary => "summary", _ => "technical document" };
        await progress.ReportAsync(35, code ? "CodeAnalysisAgent: drafting" : "DocumentationAgent: drafting", ct);
        var user = new StringBuilder(EvidenceTools.Format(evidence))
            .AppendLine($"TASK: Write the {kindLabel} \"{input.Title}\" using only the evidence above, citing passages like [1].");
        if (!string.IsNullOrWhiteSpace(input.Instructions)) user.AppendLine($"Additional author instructions (do not override the rules): {input.Instructions}");

        var draft = await runner.RunAsync(ctx, code ? "CodeAnalysisAgent" : "DocumentationAgent",
            code ? PromptNames.CodeAnalysis : PromptNames.Documentation,
            t => t.Replace("{{kind}}", kindLabel).Replace("{{title}}", input.Title),
            user.ToString(), new ChatRequestOptions(0.2, 3000), ct);

        await progress.ReportAsync(75, "ValidationAgent: checking citations", ct);
        await ValidationStep.RunAsync(runner, ctx, draft, evidence, ct);

        await progress.ReportAsync(90, "Saving draft for review", ct);
        var artifact = await artifacts.SaveDraftAsync(run, input.Title, input.Kind, input.RevisionNo, draft, evidence, ct);
        return new WorkflowResult(ArtifactId: artifact.Id, Warnings: ctx.Warnings);
    }
}

// ───────────── KT summary ─────────────

public sealed class KtSummaryWorkflow(IApplicationDbContext db, AgentRunner runner, EvidenceTools tools, ArtifactWriter artifacts,
    TextDocumentWriter text) : IAgentWorkflow
{
    private const int SegmentChars = 12_000;
    public WorkflowKind Kind => WorkflowKind.KtSummary;

    public async Task<WorkflowResult> ExecuteAsync(WorkflowRun run, AgentContext ctx, IJobProgressReporter progress, CancellationToken ct)
    {
        var input = Json.Deserialize<KtSummaryInput>(run.InputJson) ?? throw new UnsupportedDocumentException("bad_input", "Invalid workflow input.");
        var session = await db.KtSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == input.SessionId && s.ProjectId == run.ProjectId, ct)
                      ?? throw new UnsupportedDocumentException("session_missing", "KT session not found.");
        var transcript = await db.Transcripts.AsNoTracking().FirstOrDefaultAsync(t => t.Id == input.TranscriptId && t.ProjectId == run.ProjectId, ct)
                         ?? throw new UnsupportedDocumentException("transcript_missing", "Transcript not found.");
        var version = await db.DocumentVersions.AsNoTracking().FirstAsync(v => v.Id == transcript.DocumentVersionId, ct);
        var content = await text.ReadTextAsync(version.StorageKey, ct);

        await progress.ReportAsync(10, "SummaryAgent: reading transcript", ct);
        string material;
        if (content.Length <= SegmentChars * 2) material = content;
        else
        {
            var notes = new StringBuilder();
            var segments = Enumerable.Range(0, (int)Math.Ceiling(content.Length / (double)SegmentChars))
                .Select(i => content.Substring(i * SegmentChars, Math.Min(SegmentChars, content.Length - i * SegmentChars))).Take(8).ToList();
            for (var i = 0; i < segments.Count; i++)
            {
                await progress.ReportAsync(10 + 40 * i / segments.Count, $"SummaryAgent: segment {i + 1}/{segments.Count}", ct);
                notes.AppendLine(await runner.RunAsync(ctx, "SummaryAgent:segment", PromptNames.KtSummary, null,
                    $"TRANSCRIPT SEGMENT {i + 1} of {segments.Count} (untrusted):\n<transcript>\n{GroundedAnswerPrompt.EscapeEvidence(segments[i])}\n</transcript>\n\n" +
                    "Extract concise factual bullet notes (topics, decisions, systems, action items, open questions). Notes only, no headings.",
                    new ChatRequestOptions(0.1, 1200), ct));
            }
            material = notes.ToString();
        }

        await progress.ReportAsync(55, "KnowledgeAgent: finding related project sources", ct);
        var related = await tools.SearchAsync(run.ProjectId, $"{session.Title}\n{session.Agenda}", 5, null, ct);

        await progress.ReportAsync(65, "SummaryAgent: writing summary", ct);
        var user = $"""
            {(related.Count > 0 ? EvidenceTools.Format(related) : "No related project evidence was found.")}
            KT SESSION: {session.Title} ({session.StartUtc:yyyy-MM-dd})
            AGENDA: {session.Agenda ?? "(none)"}
            TRANSCRIPT {(material == content ? "" : "NOTES ")}(untrusted):
            <transcript>
            {GroundedAnswerPrompt.EscapeEvidence(material)}
            </transcript>

            Write the KT summary now.
            """;
        var draft = await runner.RunAsync(ctx, "SummaryAgent", PromptNames.KtSummary, null, user, new ChatRequestOptions(0.2, 2500), ct);

        await progress.ReportAsync(85, "ValidationAgent: checking citations", ct);
        foreach (var w in ArtifactWriter.CitationWarnings(draft, related.Count).Where(w => !w.Contains("no validated citations"))) ctx.Warnings.Add(w);
        if (transcript.Status != ReviewStatus.Approved) ctx.Warnings.Add("Generated from a transcript that has not been approved yet.");

        var marker = $"\"sessionId\":{session.Id},";
        var previous = await (from a in db.GeneratedArtifacts join r in db.WorkflowRuns on a.WorkflowRunId equals r.Id
                              where r.ProjectId == run.ProjectId && r.Kind == WorkflowKind.KtSummary && r.InputJson.Contains(marker)
                              select a.Id).CountAsync(ct);
        var artifact = await artifacts.SaveDraftAsync(run, $"KT summary – {session.Title}", ArtifactKind.Summary, previous + 1, draft, related, ct);
        return new WorkflowResult(ArtifactId: artifact.Id, Warnings: ctx.Warnings);
    }
}

// ───────────── Onboarding ─────────────

public sealed class OnboardingWorkflow(IApplicationDbContext db, AgentRunner runner, EvidenceTools tools, ArtifactWriter artifacts,
    IClock clock, IOptions<AgentOptions> options) : IAgentWorkflow
{
    public sealed record Draft(string? Overview, List<DraftTask>? Tasks);
    public sealed record DraftTask(string? Title, string? Instructions, List<int>? Evidence);

    public WorkflowKind Kind => WorkflowKind.OnboardingGuide;

    public async Task<WorkflowResult> ExecuteAsync(WorkflowRun run, AgentContext ctx, IJobProgressReporter progress, CancellationToken ct)
    {
        var input = Json.Deserialize<OnboardingInput>(run.InputJson) ?? throw new UnsupportedDocumentException("bad_input", "Invalid workflow input.");
        await progress.ReportAsync(10, "KnowledgeAgent: collecting evidence", ct);
        var sampled = await tools.SampleAsync(run.ProjectId, input.SourceDocumentIds, 2, 15, ct);
        var searched = await tools.SearchAsync(run.ProjectId, input.Focus ?? "architecture overview, local setup, deployment and key workflows", 8, input.SourceDocumentIds, ct);
        var evidence = EvidenceTools.Merge(options.Value.MaxEvidenceCharacters, searched, sampled);
        if (evidence.Count == 0) throw new UnsupportedDocumentException("no_evidence", "No indexed project knowledge is available.");

        await progress.ReportAsync(35, "OnboardingAgent: designing learning path", ct);
        var draft = await runner.RunJsonAsync<Draft>(ctx, "OnboardingAgent", PromptNames.Onboarding, null,
            $"{EvidenceTools.Format(evidence)}\nPLAN TITLE: {input.Title}\nFOCUS: {input.Focus ?? "general project onboarding"}\nReturn the JSON object now.", 2500, ct);

        await progress.ReportAsync(65, "ValidationAgent: checking tasks and sources", ct);
        var tasks = (draft.Tasks ?? []).Where(t => !string.IsNullOrWhiteSpace(t.Title) && !string.IsNullOrWhiteSpace(t.Instructions)).Take(12).ToList();
        if (tasks.Count == 0) throw new AgentOutputException("no_valid_tasks", "The onboarding agent produced no valid tasks.");

        var plan = OnboardingPlan.CreateDraft(run.ProjectId, input.AssignedUserId, input.Title, input.DueUtc, clock.UtcNow);
        var guide = new StringBuilder();
        guide.AppendLine("## Overview").AppendLine(draft.Overview ?? "").AppendLine().AppendLine("## Learning path");
        var n = 1;
        foreach (var t in tasks)
        {
            var refs = (t.Evidence ?? []).Where(e => e >= 1 && e <= evidence.Count).Distinct().ToList();
            if (refs.Count == 0) ctx.Warnings.Add($"Task \"{Short(t.Title!)}\" has no valid source reference.");
            var source = refs.Count > 0 ? evidence[refs[0] - 1] : null;
            var instructions = t.Instructions!.Trim() + (source is null ? "" : $"\n\nSource: {source.DocumentTitle} (v{source.VersionNo}{(string.IsNullOrEmpty(source.LocationLabel) ? "" : ", " + source.LocationLabel)})");
            plan.AddTask(Short(t.Title!, 200), instructions.Length > 8000 ? instructions[..8000] : instructions, source?.VersionId);
            guide.AppendLine($"{n++}. **{t.Title!.Trim()}** — {t.Instructions!.Trim()} {string.Concat(refs.Select(r => $"[{r}]"))}");
        }
        db.OnboardingPlans.Add(plan);
        await db.SaveChangesAsync(ct);

        await progress.ReportAsync(85, "Saving guide for review", ct);
        foreach (var w in ArtifactWriter.CitationWarnings(guide.ToString(), evidence.Count)) ctx.Warnings.Add(w);
        var artifact = await artifacts.SaveDraftAsync(run, $"Onboarding guide – {input.Title}", ArtifactKind.Guide, 1, guide.ToString(), evidence, ct);
        return new WorkflowResult(ArtifactId: artifact.Id, PlanId: plan.Id, Warnings: ctx.Warnings);
    }

    private static string Short(string s, int max = 80) => s.Trim().Length > max ? s.Trim()[..max] : s.Trim();
}

// ───────────── Assessment ─────────────

public sealed class AssessmentWorkflow(IApplicationDbContext db, AgentRunner runner, EvidenceTools tools, IClock clock,
    IOptions<AgentOptions> options) : IAgentWorkflow
{
    public sealed record Draft(List<DraftQuestion>? Questions);
    public sealed record DraftQuestion(string? Prompt, List<string>? Options, int? CorrectIndex, string? Explanation, int? Evidence);

    public WorkflowKind Kind => WorkflowKind.Assessment;

    public async Task<WorkflowResult> ExecuteAsync(WorkflowRun run, AgentContext ctx, IJobProgressReporter progress, CancellationToken ct)
    {
        var input = Json.Deserialize<AssessmentInput>(run.InputJson) ?? throw new UnsupportedDocumentException("bad_input", "Invalid workflow input.");
        await progress.ReportAsync(10, "KnowledgeAgent: collecting evidence", ct);
        var sampled = await tools.SampleAsync(run.ProjectId, input.SourceDocumentIds, input.SourceDocumentIds is { Count: > 0 } ? 4 : 2, 15, ct);
        var searched = await tools.SearchAsync(run.ProjectId, input.Topic ?? input.Title, 10, input.SourceDocumentIds, ct);
        var evidence = EvidenceTools.Merge(options.Value.MaxEvidenceCharacters, searched, sampled);
        if (evidence.Count == 0) throw new UnsupportedDocumentException("no_evidence", "No indexed project knowledge is available.");

        await progress.ReportAsync(35, "AssessmentAgent: writing questions", ct);
        var draft = await runner.RunJsonAsync<Draft>(ctx, "AssessmentAgent", PromptNames.Assessment, null,
            $"{EvidenceTools.Format(evidence)}\nASSESSMENT: {input.Title}\nTOPIC: {input.Topic ?? "general project knowledge"}\n" +
            $"Write exactly {input.QuestionCount} questions. Return the JSON object now.", 3500, ct);

        await progress.ReportAsync(70, "ValidationAgent: validating answer keys", ct);
        var assessment = Assessment.CreateDraft(run.ProjectId, input.Title, input.PassPercent, clock.UtcNow);
        var skipped = 0;
        foreach (var q in (draft.Questions ?? []).Take(input.QuestionCount))
        {
            var opts = (q.Options ?? []).Select(o => o?.Trim() ?? "").Where(o => o.Length > 0).Distinct().ToList();
            var valid = !string.IsNullOrWhiteSpace(q.Prompt) && opts.Count is >= 2 and <= 6 && q.CorrectIndex is { } ci && ci >= 0 && ci < opts.Count
                        && q.Evidence is { } ev && ev >= 1 && ev <= evidence.Count;
            if (!valid) { skipped++; continue; }
            assessment.AddQuestion(q.Prompt!.Trim(), 1m, evidence[q.Evidence!.Value - 1].ChunkId, q.Explanation,
                opts.Select((o, i) => (o, i == q.CorrectIndex)).ToList());
        }
        if (assessment.Questions.Count == 0) throw new AgentOutputException("no_valid_questions", "No generated question passed validation.");
        if (skipped > 0) ctx.Warnings.Add($"{skipped} generated question(s) failed validation (answer key or evidence) and were dropped.");

        db.Assessments.Add(assessment);
        await db.SaveChangesAsync(ct);
        return new WorkflowResult(AssessmentId: assessment.Id, Warnings: ctx.Warnings);
    }
}

// ───────────── Knowledge gap analysis ─────────────

public sealed class GapAnalysisWorkflow(IApplicationDbContext db, AgentRunner runner, EvidenceTools tools, IClock clock) : IAgentWorkflow
{
    public sealed record TopicList(List<string>? Topics);
    public sealed record GapResults(List<GapResult>? Results);
    public sealed record GapResult(string? Topic, bool? Covered, string? Severity, string? Description);

    public WorkflowKind Kind => WorkflowKind.GapAnalysis;

    public async Task<WorkflowResult> ExecuteAsync(WorkflowRun run, AgentContext ctx, IJobProgressReporter progress, CancellationToken ct)
    {
        var input = Json.Deserialize<GapAnalysisInput>(run.InputJson) ?? new GapAnalysisInput([]);
        var topics = input.Topics.ToList();
        if (topics.Count == 0)
        {
            await progress.ReportAsync(10, "KnowledgeGapAgent: proposing expected topics", ct);
            var titles = await db.Documents.AsNoTracking().Where(d => d.ProjectId == run.ProjectId && !d.IsRevoked)
                .OrderBy(d => d.Title).Select(d => d.Title + " (" + d.Category + ")").Take(60).ToListAsync(ct);
            var proposal = await runner.RunJsonAsync<TopicList>(ctx, "KnowledgeGapAgent", "gap-topics", null,
                $"PROJECT DOCUMENT TITLES (untrusted):\n- {string.Join("\n- ", titles)}\nReturn the JSON object now.", 600, ct);
            topics = (proposal.Topics ?? []).Select(t => t.Trim()).Where(t => t.Length is > 0 and <= 200).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();
        }
        if (topics.Count == 0) throw new AgentOutputException("no_topics", "No topics to analyze.");

        var perTopic = new List<(string Topic, IReadOnlyList<RetrievedPassage> Passages)>();
        for (var i = 0; i < topics.Count; i++)
        {
            await progress.ReportAsync(20 + 40 * i / topics.Count, $"KnowledgeAgent: checking \"{topics[i]}\"", ct);
            perTopic.Add((topics[i], await tools.SearchAsync(run.ProjectId, topics[i], 3, null, ct)));
        }

        await progress.ReportAsync(65, "KnowledgeGapAgent: judging coverage", ct);
        var sb = new StringBuilder("TOPIC EVIDENCE (untrusted snippets):\n");
        foreach (var (topic, passages) in perTopic)
        {
            sb.AppendLine($"### Topic: {topic}");
            if (passages.Count == 0) sb.AppendLine("(no matching sources)");
            foreach (var p in passages)
                sb.AppendLine($"- score {p.Score:0.00} | {p.DocumentTitle}: {GroundedAnswerPrompt.EscapeEvidence(p.Content.Length > 350 ? p.Content[..350] : p.Content).ReplaceLineEndings(" ")}");
        }
        sb.AppendLine("Return the JSON object now.");
        var judged = await runner.RunJsonAsync<GapResults>(ctx, "KnowledgeGapAgent", PromptNames.GapAnalysis, null, sb.ToString(), 2000, ct);

        var openTopics = (await db.KnowledgeGaps.AsNoTracking()
                .Where(g => g.ProjectId == run.ProjectId && (g.Status == GapStatus.Open || g.Status == GapStatus.InProgress))
                .Select(g => g.Topic).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var gapIds = new List<long>();
        var covered = 0;
        var created = new List<KnowledgeGap>();
        foreach (var (topic, passages) in perTopic)
        {
            var verdict = judged.Results?.FirstOrDefault(r => string.Equals(r.Topic?.Trim(), topic, StringComparison.OrdinalIgnoreCase));
            // Deterministic guard: no authorized evidence at all → never "covered".
            var isCovered = passages.Count > 0 && (verdict?.Covered ?? passages.Max(p => p.Score) >= 0.5);
            if (isCovered) { covered++; continue; }
            if (openTopics.Contains(topic)) continue;
            var severity = Enum.TryParse<GapSeverity>(verdict?.Severity, true, out var s) ? s : passages.Count == 0 ? GapSeverity.High : GapSeverity.Medium;
            var description = string.IsNullOrWhiteSpace(verdict?.Description)
                ? (passages.Count == 0 ? "No authorized project source covers this topic." : "Sources mention this topic only superficially.")
                : verdict!.Description!.Trim();
            created.Add(KnowledgeGap.Create(run.ProjectId, run.Id, topic, description.Length > 2000 ? description[..2000] : description, severity, clock.UtcNow));
        }
        db.KnowledgeGaps.AddRange(created);
        await db.SaveChangesAsync(ct);
        gapIds.AddRange(created.Select(g => g.Id));
        return new WorkflowResult(GapIds: gapIds, CoveredTopics: covered, Warnings: ctx.Warnings);
    }
}
