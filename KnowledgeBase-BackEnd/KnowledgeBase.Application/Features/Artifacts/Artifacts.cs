using System.Text.Json;
using KnowledgeBase.Application.Abstractions.Documents;
using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Features.Workflows;
using KnowledgeBase.Application.Security;
using KnowledgeBase.Application.Services;
using KnowledgeBase.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Application.Features.Artifacts;

/// <summary>Stored artifact format: a machine-readable sources header followed by Markdown with [n] markers.</summary>
public static class ArtifactContent
{
    private const string Prefix = "<!-- kh:sources ";
    private const string Suffix = " -->";

    public sealed record SourceRef(int N, long ChunkId, double? Score);

    public static string Compose(string markdown, IReadOnlyList<SourceRef> sources) =>
        $"{Prefix}{JsonSerializer.Serialize(sources, Json.Options)}{Suffix}\n{markdown.Trim()}\n";

    public static (string Markdown, IReadOnlyList<SourceRef> Sources) Parse(string stored)
    {
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return (stored, []);
        var end = stored.IndexOf(Suffix, Prefix.Length, StringComparison.Ordinal);
        if (end < 0) return (stored, []);
        var json = stored[Prefix.Length..end];
        IReadOnlyList<SourceRef> sources;
        try { sources = JsonSerializer.Deserialize<List<SourceRef>>(json, Json.Options) ?? []; }
        catch (JsonException) { sources = []; }
        return (stored[(end + Suffix.Length)..].TrimStart('\n', '\r'), sources);
    }
}

// ───────────── DTOs ─────────────

public sealed record ArtifactListItemDto(long Id, string Title, string Kind, int RevisionNo, string Status, DateTime CreatedUtc,
    string RequestedBy, string? ReviewedBy, DateTime? ReviewedUtc, bool PublishedToKnowledgeBase, long WorkflowRunId);

public sealed record ArtifactDetailDto(long Id, long ProjectId, string Title, string Kind, int RevisionNo, string Status,
    string Markdown, IReadOnlyList<CitationDto> Citations, string? ReviewComment, string RequestedBy, string? ReviewedBy,
    DateTime CreatedUtc, DateTime? ReviewedUtc, bool PublishedToKnowledgeBase, long DocumentVersionId, long WorkflowRunId,
    IReadOnlyList<string> Warnings, bool CanReview);

public sealed record ExportFileDto(byte[] Content, string FileName, string ContentType);

// ───────────── Queries ─────────────

public sealed record ListArtifactsQuery(long ProjectId, ListRequest List) : IQuery<PagedResult<ArtifactListItemDto>>, IProjectScoped;

internal sealed class ArtifactRow
{
    public long Id { get; init; }
    public string Title { get; init; } = "";
    public ArtifactKind Kind { get; init; }
    public int RevisionNo { get; init; }
    public ReviewStatus Status { get; init; }
    public DateTime CreatedUtc { get; init; }
    public Guid RequestedByUserId { get; init; }
    public Guid? ReviewedByUserId { get; init; }
    public DateTime? ReviewedUtc { get; init; }
    public bool PublishedToKnowledgeBase { get; init; }
    public long WorkflowRunId { get; init; }
}

internal sealed class ListArtifactsHandler(IApplicationDbContext db, IProjectAccess access, IUserDirectory users)
    : IQueryHandler<ListArtifactsQuery, PagedResult<ArtifactListItemDto>>
{
    internal static readonly ListSpec<ArtifactRow> Spec = new ListSpec<ArtifactRow>()
        .Column("title", x => x.Title).Column("kind", x => x.Kind).Column("revisionNo", x => x.RevisionNo).Column("status", x => x.Status)
        .Column("createdUtc", x => x.CreatedUtc).Column("reviewedUtc", x => x.ReviewedUtc)
        .Column("publishedToKnowledgeBase", x => x.PublishedToKnowledgeBase)
        .Searchable(x => x.Title)
        .DefaultSort("-createdUtc");

    public async Task<PagedResult<ArtifactListItemDto>> Handle(ListArtifactsQuery q, CancellationToken ct)
    {
        await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var query = from a in db.GeneratedArtifacts.AsNoTracking()
                    join r in db.WorkflowRuns.AsNoTracking() on a.WorkflowRunId equals r.Id
                    join v in db.DocumentVersions.AsNoTracking() on a.DocumentVersionId equals v.Id
                    where a.ProjectId == q.ProjectId
                    select new ArtifactRow
                    {
                        Id = a.Id, Title = a.Title, Kind = a.Kind, RevisionNo = a.RevisionNo, Status = a.Status, CreatedUtc = r.CreatedUtc,
                        RequestedByUserId = r.RequestedByUserId, ReviewedByUserId = a.ReviewedByUserId, ReviewedUtc = a.ReviewedUtc,
                        PublishedToKnowledgeBase = v.Status != DocumentStatus.Pending, WorkflowRunId = a.WorkflowRunId
                    };
        var page = await Spec.ToPageAsync(query, q.List, ct);
        var names = await users.GetUsersAsync(page.Items.Select(r => r.RequestedByUserId)
            .Concat(page.Items.Where(r => r.ReviewedByUserId != null).Select(r => r.ReviewedByUserId!.Value)), ct);
        return page.Map(x => new ArtifactListItemDto(x.Id, x.Title, x.Kind.ToString(), x.RevisionNo, x.Status.ToString(),
            x.CreatedUtc, names.GetValueOrDefault(x.RequestedByUserId)?.DisplayName ?? "Unknown",
            x.ReviewedByUserId is { } rid ? names.GetValueOrDefault(rid)?.DisplayName : null, x.ReviewedUtc,
            x.PublishedToKnowledgeBase, x.WorkflowRunId));
    }
}

public sealed record GetArtifactQuery(long ProjectId, long ArtifactId) : IQuery<ArtifactDetailDto>, IProjectScoped;

internal sealed class GetArtifactHandler(IApplicationDbContext db, IProjectAccess access, IUserDirectory users,
    TextDocumentWriter text, CitationBuilder citations) : IQueryHandler<GetArtifactQuery, ArtifactDetailDto>
{
    public async Task<ArtifactDetailDto> Handle(GetArtifactQuery q, CancellationToken ct)
    {
        var info = await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var a = await db.GeneratedArtifacts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == q.ArtifactId && x.ProjectId == q.ProjectId, ct)
                ?? throw new NotFoundException("Artifact not found.");
        var run = await db.WorkflowRuns.AsNoTracking().FirstAsync(r => r.Id == a.WorkflowRunId, ct);
        var v = await db.DocumentVersions.AsNoTracking().FirstAsync(x => x.Id == a.DocumentVersionId, ct);
        var stored = await text.ReadTextAsync(v.StorageKey, ct);
        var (markdown, sources) = ArtifactContent.Parse(stored);
        var resolved = await citations.BuildAsync(q.ProjectId, sources.Select(s => (s.N, s.ChunkId, s.Score is null ? (decimal?)null : (decimal)s.Score)), ct);
        var cites = sources.Select(s => resolved.TryGetValue(s.ChunkId, out var c) ? c with { Ordinal = s.N } : null)
            .Where(c => c is not null).Cast<CitationDto>().OrderBy(c => c.Ordinal).ToList();
        var result = Json.Deserialize<WorkflowResult>(run.ResultJson);
        var names = await users.GetUsersAsync(new[] { run.RequestedByUserId }.Concat(a.ReviewedByUserId is { } r ? [r] : []), ct);

        return new ArtifactDetailDto(a.Id, a.ProjectId, a.Title, a.Kind.ToString(), a.RevisionNo, a.Status.ToString(), markdown, cites,
            a.ReviewComment, names.GetValueOrDefault(run.RequestedByUserId)?.DisplayName ?? "Unknown",
            a.ReviewedByUserId is { } rid ? names.GetValueOrDefault(rid)?.DisplayName : null, run.CreatedUtc, a.ReviewedUtc,
            v.Status != DocumentStatus.Pending, a.DocumentVersionId, a.WorkflowRunId, result?.Warnings ?? [],
            info.Has(ProjectPermission.ReviewContent));
    }
}

public sealed record ExportArtifactQuery(long ProjectId, long ArtifactId, string Format) : IQuery<ExportFileDto>, IProjectScoped;

internal sealed class ExportArtifactHandler(IApplicationDbContext db, IProjectAccess access, TextDocumentWriter text, IArtifactExporter exporter)
    : IQueryHandler<ExportArtifactQuery, ExportFileDto>
{
    public async Task<ExportFileDto> Handle(ExportArtifactQuery q, CancellationToken ct)
    {
        await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var a = await db.GeneratedArtifacts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == q.ArtifactId && x.ProjectId == q.ProjectId, ct)
                ?? throw new NotFoundException("Artifact not found.");
        if (a.Status != ReviewStatus.Approved) throw new ConflictException("Only approved artifacts can be exported.");
        var v = await db.DocumentVersions.AsNoTracking().FirstAsync(x => x.Id == a.DocumentVersionId, ct);
        var (markdown, sources) = ArtifactContent.Parse(await text.ReadTextAsync(v.StorageKey, ct));

        var chunkIds = sources.Select(s => s.ChunkId).ToList();
        var labels = await db.DocumentChunks.AsNoTracking().Where(c => chunkIds.Contains(c.Id))
            .Select(c => new { c.Id, Title = c.DocumentVersion!.Document!.Title, c.DocumentVersion.VersionNo, c.SourceLocatorJson })
            .ToDictionaryAsync(c => c.Id, ct);
        var sourceList = string.Join("\n", sources.Select(s => labels.TryGetValue(s.ChunkId, out var l)
            ? $"[{s.N}] {l.Title} v{l.VersionNo} {Domain.ValueObjects.SourceLocation.FromJson(l.SourceLocatorJson).ToLabel()}"
            : $"[{s.N}] (source unavailable)"));
        var footer = $"Review status: Approved (revision {a.RevisionNo}). Generated by KnowledgeHub AI and approved by a human reviewer.\n\nSources\n{sourceList}";
        var safeName = string.Concat(a.Title.Where(ch => char.IsLetterOrDigit(ch) || ch is ' ' or '-' or '_')).Trim().Replace(' ', '_');
        if (safeName.Length == 0) safeName = "artifact";

        return q.Format.Equals("md", StringComparison.OrdinalIgnoreCase)
            ? new ExportFileDto(exporter.ToMarkdown(a.Title, markdown, footer), $"{safeName}.md", "text/markdown")
            : new ExportFileDto(exporter.ToDocx(a.Title, markdown, footer), $"{safeName}.docx",
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
    }
}

// ───────────── Commands ─────────────

public sealed record GenerateArtifactCommand(long ProjectId, string Title, string Kind, IReadOnlyList<long> SourceDocumentIds, string? Instructions)
    : ICommand<WorkflowStartedDto>, IProjectScoped;

internal sealed class GenerateArtifactValidator : IValidator<GenerateArtifactCommand>
{
    public IEnumerable<(string Field, string Message)> Validate(GenerateArtifactCommand c)
    {
        if (string.IsNullOrWhiteSpace(c.Title) || c.Title.Length > 200) yield return ("title", "Title is required (max 200).");
        if (!Enum.TryParse<ArtifactKind>(c.Kind, true, out _)) yield return ("kind", "Kind must be Guide, Summary or TechnicalDoc.");
        if (c.SourceDocumentIds.Count == 0) yield return ("sourceDocumentIds", "Select at least one approved source document.");
        if (c.SourceDocumentIds.Count > 25) yield return ("sourceDocumentIds", "Select at most 25 source documents.");
        if (c.Instructions?.Length > 4000) yield return ("instructions", "Instructions must be at most 4000 characters.");
    }
}

internal sealed class GenerateArtifactHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, WorkflowLauncher launcher)
    : ICommandHandler<GenerateArtifactCommand, WorkflowStartedDto>
{
    public async Task<WorkflowStartedDto> Handle(GenerateArtifactCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.GenerateContent, ct);
        var ids = c.SourceDocumentIds.Distinct().ToList();
        var ready = await db.Documents.CountAsync(d => d.ProjectId == c.ProjectId && ids.Contains(d.Id) && !d.IsRevoked && d.Versions.Any(v => v.IsPublished), ct);
        if (ready != ids.Count) throw ValidationException.For("sourceDocumentIds", "All sources must be Ready, published documents in this project.");
        var kind = Enum.Parse<ArtifactKind>(c.Kind, true);
        return await launcher.LaunchAsync(c.ProjectId, user.UserId, WorkflowKind.TechnicalDoc,
            new DocumentationInput(c.Title.Trim(), kind, ids, c.Instructions), ct);
    }
}

public sealed record ReviewArtifactCommand(long ProjectId, long ArtifactId, bool Approve, string? Comment) : ICommand<Unit>, IProjectScoped;

internal sealed class ReviewArtifactHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IClock clock)
    : ICommandHandler<ReviewArtifactCommand, Unit>
{
    public async Task<Unit> Handle(ReviewArtifactCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ReviewContent, ct);
        var a = await db.GeneratedArtifacts.FirstOrDefaultAsync(x => x.Id == c.ArtifactId && x.ProjectId == c.ProjectId, ct)
                ?? throw new NotFoundException("Artifact not found.");
        if (c.Approve) a.Approve(user.UserId, c.Comment, clock.UtcNow);
        else
        {
            if (string.IsNullOrWhiteSpace(c.Comment)) throw ValidationException.For("comment", "Describe the changes you need.");
            a.RequestChanges(user.UserId, c.Comment, clock.UtcNow);
        }

        // Onboarding guides activate their plan on approval.
        if (c.Approve && a.Kind == ArtifactKind.Guide)
        {
            var run = await db.WorkflowRuns.AsNoTracking().FirstAsync(r => r.Id == a.WorkflowRunId, ct);
            var planId = Json.Deserialize<WorkflowResult>(run.ResultJson)?.PlanId;
            if (planId is not null)
            {
                var plan = await db.OnboardingPlans.Include(p => p.Tasks).FirstOrDefaultAsync(p => p.Id == planId && p.ProjectId == c.ProjectId, ct);
                if (plan is { Status: PlanStatus.Draft } && plan.Tasks.Count > 0) plan.Activate();
            }
        }
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record RegenerateArtifactCommand(long ProjectId, long ArtifactId, string? Instructions) : ICommand<WorkflowStartedDto>, IProjectScoped;

internal sealed class RegenerateArtifactHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, WorkflowLauncher launcher)
    : ICommandHandler<RegenerateArtifactCommand, WorkflowStartedDto>
{
    public async Task<WorkflowStartedDto> Handle(RegenerateArtifactCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.GenerateContent, ct);
        var a = await db.GeneratedArtifacts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == c.ArtifactId && x.ProjectId == c.ProjectId, ct)
                ?? throw new NotFoundException("Artifact not found.");
        var run = await db.WorkflowRuns.AsNoTracking().FirstAsync(r => r.Id == a.WorkflowRunId, ct);
        if (run.Kind != WorkflowKind.TechnicalDoc) throw new ConflictException("Only documentation artifacts can be regenerated from here.");
        var input = Json.Deserialize<DocumentationInput>(run.InputJson) ?? throw new ConflictException("Original request is unavailable.");
        var instructions = string.Join("\n\n", new[] { input.Instructions, a.ReviewComment is null ? null : $"Reviewer feedback to address: {a.ReviewComment}", c.Instructions }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        return await launcher.LaunchAsync(c.ProjectId, user.UserId, WorkflowKind.TechnicalDoc,
            input with { Instructions = instructions, PreviousArtifactId = a.Id, RevisionNo = a.RevisionNo + 1 }, ct);
    }
}

public sealed record PublishArtifactCommand(long ProjectId, long ArtifactId) : ICommand<long>, IProjectScoped;

/// <summary>Approval and publication are separate: publishing indexes the approved artifact into the knowledge base.</summary>
internal sealed class PublishArtifactHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IClock clock, JobScheduler scheduler)
    : ICommandHandler<PublishArtifactCommand, long>
{
    public async Task<long> Handle(PublishArtifactCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ReviewContent, ct);
        var a = await db.GeneratedArtifacts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == c.ArtifactId && x.ProjectId == c.ProjectId, ct)
                ?? throw new NotFoundException("Artifact not found.");
        if (a.Status != ReviewStatus.Approved) throw new ConflictException("Approve the artifact before publishing it.");
        var job = await scheduler.EnqueueDocumentJobAsync(c.ProjectId, user.UserId, JobKind.Ingest, a.DocumentVersionId, clock.UtcNow, ct);
        await db.SaveChangesAsync(ct);
        return job.Id;
    }
}
