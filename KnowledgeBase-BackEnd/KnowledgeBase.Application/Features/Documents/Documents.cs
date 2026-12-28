using KnowledgeBase.Application.Abstractions.Documents;
using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Behaviors;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Security;
using KnowledgeBase.Application.Services;
using KnowledgeBase.Domain.Entities.Documents;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Application.Features.Documents;

// ───────────── DTOs ─────────────

public sealed record DocumentListItemDto(long Id, string Title, string Category, string? Description, string Status,
    int LatestVersionNo, int? PublishedVersionNo, string FileName, string MimeType, long ByteLength,
    DateTime UpdatedUtc, Guid UploadedByUserId, string UploadedBy, int ChunkCount, string? ErrorCode);

public sealed record DocumentVersionDto(long Id, int VersionNo, string FileName, string MimeType, long ByteLength, string ContentHash,
    string Status, bool IsPublished, DateTime CreatedUtc, DateTime? ReadyUtc, string? ErrorCode, string UploadedBy,
    int ChunkCount, long? LatestJobId, string? LatestJobStatus);

public sealed record DocumentDetailDto(long Id, long ProjectId, string Title, string Category, string? Description, bool IsRevoked,
    DateTime CreatedUtc, string CreatedBy, bool CanManage, IReadOnlyList<DocumentVersionDto> Versions);

public sealed record ChunkDto(long Id, int Ordinal, int TokenCount, string Content, string Location);

public sealed record ChunkSourceDto(long ChunkId, long DocumentId, long VersionId, string DocumentTitle, int VersionNo,
    string FileName, string MimeType, bool IsPublished, string Location, IReadOnlyList<int> Pages, string? Heading,
    int Ordinal, string Content, long? PreviousChunkId, long? NextChunkId);

public sealed record UploadAcceptedDto(long DocumentId, long VersionId, long JobId) : IHasEntityKey
{
    public string EntityKey => DocumentId.ToString();
}

public sealed record SourceFileDto(Stream Content, string FileName, string MimeType);

internal static class DocumentRules
{
    public static readonly string[] HiddenCategories = [Document.Categories.Generated, Document.Categories.Transcript];

    public static bool CanManage(ProjectAccessInfo access, Document doc, Guid userId) =>
        access.Has(ProjectPermission.ManageDocuments) || (access.Has(ProjectPermission.UploadDocuments) && doc.CreatedByUserId == userId);
}

// ───────────── Queries ─────────────

public sealed record ListDocumentsQuery(long ProjectId, ListRequest List) : IQuery<PagedResult<DocumentListItemDto>>, IProjectScoped;

internal sealed class DocumentRow
{
    public long Id { get; init; }
    public string Title { get; init; } = "";
    public string Category { get; init; } = "";
    public string? Description { get; init; }
    public bool IsRevoked { get; init; }
    public DocumentStatus? Status { get; init; }
    public int? VersionNo { get; init; }
    public int? PublishedVersionNo { get; init; }
    public string? FileName { get; init; }
    public string? MimeType { get; init; }
    public long? ByteLength { get; init; }
    public DateTime? UploadedUtc { get; init; }
    public Guid? UploadedByUserId { get; init; }
    public string? ErrorCode { get; init; }
    public int ChunkCount { get; init; }
}

internal sealed class ListDocumentsHandler(IApplicationDbContext db, IProjectAccess access, IUserDirectory users)
    : IQueryHandler<ListDocumentsQuery, PagedResult<DocumentListItemDto>>
{
    internal static readonly ListSpec<DocumentRow> Spec = new ListSpec<DocumentRow>()
        .Column("title", x => x.Title).Column("category", x => x.Category).Column("status", x => x.Status)
        .Column("isRevoked", x => x.IsRevoked).Column("latestVersionNo", x => x.VersionNo).Column("publishedVersionNo", x => x.PublishedVersionNo)
        .Column("fileName", x => x.FileName).Column("mimeType", x => x.MimeType).Column("byteLength", x => x.ByteLength)
        .Column("updatedUtc", x => x.UploadedUtc).Column("chunkCount", x => x.ChunkCount)
        .Searchable(x => x.Title, x => x.FileName, x => x.Description, x => x.Category)
        .DefaultSort("-updatedUtc");

    public async Task<PagedResult<DocumentListItemDto>> Handle(ListDocumentsQuery q, CancellationToken ct)
    {
        await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);

        // "status:eq:Revoked" is a convenience alias for the revoked flag; revoked documents are hidden unless asked for.
        var filters = (q.List.Filters ?? []).Select(f =>
            f.Replace(" ", "").Equals("status:eq:revoked", StringComparison.OrdinalIgnoreCase) ? "isRevoked:eq:true" : f).ToList();
        var wantsRevoked = filters.Any(f => f.StartsWith("isRevoked:", StringComparison.OrdinalIgnoreCase));
        var list = q.List with { Filters = filters };

        var query = db.Documents.AsNoTracking()
            .Where(d => d.ProjectId == q.ProjectId && (wantsRevoked || !d.IsRevoked))
            // Drafts of transcripts/generated content only appear once they were published into the knowledge base.
            .Where(d => !DocumentRules.HiddenCategories.Contains(d.Category) || d.Versions.Any(v => v.Status != DocumentStatus.Pending))
            .Where(d => d.Versions.Any())
            .Select(d => new DocumentRow
            {
                Id = d.Id, Title = d.Title, Category = d.Category, Description = d.Description, IsRevoked = d.IsRevoked,
                Status = d.Versions.OrderByDescending(v => v.VersionNo).Select(v => (DocumentStatus?)v.Status).FirstOrDefault(),
                VersionNo = d.Versions.Max(v => (int?)v.VersionNo),
                PublishedVersionNo = d.Versions.Where(v => v.IsPublished).Select(v => (int?)v.VersionNo).FirstOrDefault(),
                FileName = d.Versions.OrderByDescending(v => v.VersionNo).Select(v => v.OriginalFileName).FirstOrDefault(),
                MimeType = d.Versions.OrderByDescending(v => v.VersionNo).Select(v => v.MimeType).FirstOrDefault(),
                ByteLength = d.Versions.OrderByDescending(v => v.VersionNo).Select(v => (long?)v.ByteLength).FirstOrDefault(),
                UploadedUtc = d.Versions.Max(v => (DateTime?)v.CreatedUtc),
                UploadedByUserId = d.Versions.OrderByDescending(v => v.VersionNo).Select(v => (Guid?)v.UploadedByUserId).FirstOrDefault(),
                ErrorCode = d.Versions.OrderByDescending(v => v.VersionNo).Select(v => v.ErrorCode).FirstOrDefault(),
                ChunkCount = db.DocumentChunks.Count(c => d.Versions.Where(v => v.IsPublished).Select(v => v.Id).Contains(c.DocumentVersionId))
            });

        var page = await Spec.ToPageAsync(query, list, ct);
        var names = await users.GetUsersAsync(page.Items.Where(r => r.UploadedByUserId != null).Select(r => r.UploadedByUserId!.Value), ct);
        return page.Map(r => new DocumentListItemDto(r.Id, r.Title, r.Category, r.Description,
            r.IsRevoked ? "Revoked" : (r.Status ?? DocumentStatus.Pending).ToString(), r.VersionNo ?? 0, r.PublishedVersionNo,
            r.FileName ?? "", r.MimeType ?? "", r.ByteLength ?? 0, r.UploadedUtc ?? DateTime.MinValue, r.UploadedByUserId ?? Guid.Empty,
            r.UploadedByUserId is { } u ? names.GetValueOrDefault(u)?.DisplayName ?? "Unknown" : "Unknown", r.ChunkCount, r.ErrorCode));
    }
}

public sealed record GetDocumentQuery(long ProjectId, long DocumentId) : IQuery<DocumentDetailDto>, IProjectScoped;

internal sealed class GetDocumentHandler(IApplicationDbContext db, IProjectAccess access, IUserDirectory users, ICurrentUser user)
    : IQueryHandler<GetDocumentQuery, DocumentDetailDto>
{
    public async Task<DocumentDetailDto> Handle(GetDocumentQuery q, CancellationToken ct)
    {
        var info = await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var doc = await db.Documents.AsNoTracking().Include(d => d.Versions)
                      .FirstOrDefaultAsync(d => d.Id == q.DocumentId && d.ProjectId == q.ProjectId, ct)
                  ?? throw new NotFoundException("Document not found.");

        var versionIds = doc.Versions.Select(v => v.Id).ToList();
        var chunkCounts = await db.DocumentChunks.AsNoTracking().Where(c => versionIds.Contains(c.DocumentVersionId))
            .GroupBy(c => c.DocumentVersionId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var jobs = await db.Jobs.AsNoTracking().Where(j => j.ProjectId == q.ProjectId && j.DocumentVersionId != null && versionIds.Contains(j.DocumentVersionId.Value))
            .OrderByDescending(j => j.Id).Select(j => new { j.Id, j.Status, VersionId = j.DocumentVersionId!.Value }).ToListAsync(ct);
        var names = await users.GetUsersAsync(doc.Versions.Select(v => v.UploadedByUserId).Append(doc.CreatedByUserId), ct);

        var versions = doc.Versions.OrderByDescending(v => v.VersionNo).Select(v =>
        {
            var job = jobs.FirstOrDefault(j => j.VersionId == v.Id);
            return new DocumentVersionDto(v.Id, v.VersionNo, v.OriginalFileName, v.MimeType, v.ByteLength, Convert.ToHexString(v.ContentHash).ToLowerInvariant(),
                v.Status.ToString(), v.IsPublished, v.CreatedUtc, v.ReadyUtc, v.ErrorCode, names.GetValueOrDefault(v.UploadedByUserId)?.DisplayName ?? "Unknown",
                chunkCounts.GetValueOrDefault(v.Id), job?.Id, job?.Status.ToString());
        }).ToList();

        return new DocumentDetailDto(doc.Id, doc.ProjectId, doc.Title, doc.Category, doc.Description, doc.IsRevoked, doc.CreatedUtc,
            names.GetValueOrDefault(doc.CreatedByUserId)?.DisplayName ?? "Unknown", DocumentRules.CanManage(info, doc, user.UserId), versions);
    }
}

public sealed record ListVersionChunksQuery(long ProjectId, long VersionId, ListRequest List) : IQuery<PagedResult<ChunkDto>>, IProjectScoped;

internal sealed class ListVersionChunksHandler(IApplicationDbContext db, IProjectAccess access)
    : IQueryHandler<ListVersionChunksQuery, PagedResult<ChunkDto>>
{
    internal static readonly ListSpec<DocumentChunk> Spec = new ListSpec<DocumentChunk>()
        .Column("ordinal", x => x.Ordinal).Column("tokenCount", x => x.TokenCount)
        .Searchable(x => x.Content)
        .DefaultSort("ordinal");

    public async Task<PagedResult<ChunkDto>> Handle(ListVersionChunksQuery q, CancellationToken ct)
    {
        await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var version = await db.DocumentVersions.AsNoTracking().Include(v => v.Document)
                          .FirstOrDefaultAsync(v => v.Id == q.VersionId && v.ProjectId == q.ProjectId, ct)
                      ?? throw new NotFoundException("Version not found.");
        if (version.Document!.IsRevoked) throw new NotFoundException("Document has been revoked.");

        var query = db.DocumentChunks.AsNoTracking().Where(c => c.DocumentVersionId == q.VersionId && c.ProjectId == q.ProjectId);
        var page = await Spec.ToPageAsync(query, q.List, ct);
        return page.Map(c => new ChunkDto(c.Id, c.Ordinal, c.TokenCount, c.Content, SourceLocation.FromJson(c.SourceLocatorJson).ToLabel()));
    }
}

public sealed record GetChunkSourceQuery(long ProjectId, long ChunkId) : IQuery<ChunkSourceDto>, IProjectScoped;

internal sealed class GetChunkSourceHandler(IApplicationDbContext db, IProjectAccess access)
    : IQueryHandler<GetChunkSourceQuery, ChunkSourceDto>
{
    public async Task<ChunkSourceDto> Handle(GetChunkSourceQuery q, CancellationToken ct)
    {
        await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var c = await db.DocumentChunks.AsNoTracking()
                    .Include(x => x.DocumentVersion).ThenInclude(v => v!.Document)
                    .FirstOrDefaultAsync(x => x.Id == q.ChunkId && x.ProjectId == q.ProjectId, ct)
                ?? throw new NotFoundException("Source not found.");
        var v = c.DocumentVersion!;
        if (v.Document!.IsRevoked) throw new NotFoundException("This source has been revoked and is no longer available.");

        var prev = await db.DocumentChunks.AsNoTracking().Where(x => x.DocumentVersionId == v.Id && x.Ordinal == c.Ordinal - 1).Select(x => (long?)x.Id).FirstOrDefaultAsync(ct);
        var next = await db.DocumentChunks.AsNoTracking().Where(x => x.DocumentVersionId == v.Id && x.Ordinal == c.Ordinal + 1).Select(x => (long?)x.Id).FirstOrDefaultAsync(ct);
        var loc = SourceLocation.FromJson(c.SourceLocatorJson);
        return new ChunkSourceDto(c.Id, v.DocumentId, v.Id, v.Document.Title, v.VersionNo, v.OriginalFileName, v.MimeType, v.IsPublished,
            loc.ToLabel(), loc.Pages ?? [], loc.Heading, c.Ordinal, c.Content, prev, next);
    }
}

public sealed record GetDocumentSourceQuery(long ProjectId, long DocumentId, long? VersionId) : IQuery<SourceFileDto>, IProjectScoped;

internal sealed class GetDocumentSourceHandler(IApplicationDbContext db, IProjectAccess access, IFileStore files)
    : IQueryHandler<GetDocumentSourceQuery, SourceFileDto>
{
    public async Task<SourceFileDto> Handle(GetDocumentSourceQuery q, CancellationToken ct)
    {
        await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var doc = await db.Documents.AsNoTracking().Include(d => d.Versions)
                      .FirstOrDefaultAsync(d => d.Id == q.DocumentId && d.ProjectId == q.ProjectId, ct)
                  ?? throw new NotFoundException("Document not found.");
        if (doc.IsRevoked) throw new NotFoundException("Document has been revoked.");
        var v = q.VersionId is not null
            ? doc.Versions.FirstOrDefault(x => x.Id == q.VersionId) ?? throw new NotFoundException("Version not found.")
            : doc.Versions.FirstOrDefault(x => x.IsPublished) ?? doc.Versions.OrderByDescending(x => x.VersionNo).First();
        var stream = await files.OpenReadAsync(v.StorageKey, ct);
        return new SourceFileDto(stream, v.OriginalFileName, v.MimeType);
    }
}

// ───────────── Commands ─────────────

public sealed record UploadDocumentCommand(long ProjectId, long? ExistingDocumentId, string? Title, string? Category, string? Description,
    string FileName, Stream Content, long Length) : ICommand<UploadAcceptedDto>, IProjectScoped;

internal sealed class UploadDocumentValidator : IValidator<UploadDocumentCommand>
{
    public IEnumerable<(string Field, string Message)> Validate(UploadDocumentCommand c)
    {
        if (string.IsNullOrWhiteSpace(c.FileName)) yield return ("file", "A file is required.");
        if (c.Length <= 0) yield return ("file", "The file is empty.");
        if (c.Title?.Length > 250) yield return ("title", "Title must be at most 250 characters.");
        if (c.Category?.Length > 60) yield return ("category", "Category must be at most 60 characters.");
        if (c.Description?.Length > 1000) yield return ("description", "Description must be at most 1000 characters.");
    }
}

/// <summary>
/// Authorize → stage + hash → validate signature → document/version + job in one SQL transaction → 202.
/// Never waits for extraction, embeddings or LLM work.
/// </summary>
internal sealed class UploadDocumentHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IClock clock,
    IFileStore files, IDocumentExtractor extractor, JobScheduler scheduler, IOptions<UploadOptions> uploadOptions)
    : ICommandHandler<UploadDocumentCommand, UploadAcceptedDto>
{
    public async Task<UploadAcceptedDto> Handle(UploadDocumentCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.UploadDocuments, ct);
        var maxBytes = uploadOptions.Value.MaxFileBytes;
        if (c.Length > maxBytes) throw ValidationException.For("file", $"File exceeds the {maxBytes / 1024 / 1024} MB limit.");

        Document? existing = null;
        if (c.ExistingDocumentId is not null)
        {
            existing = await db.Documents.Include(d => d.Versions)
                           .FirstOrDefaultAsync(d => d.Id == c.ExistingDocumentId && d.ProjectId == c.ProjectId, ct)
                       ?? throw new NotFoundException("Document not found.");
            existing.EnsureNotRevoked();
        }

        var stored = await files.SaveAsync(c.Content, maxBytes, ct);
        try
        {
            FileValidationResult validation;
            await using (var check = await files.OpenReadAsync(stored.StorageKey, ct))
            {
                var header = new byte[8192];
                var read = await check.ReadAsync(header, ct);
                try { validation = extractor.Validate(c.FileName, header.AsSpan(0, read), stored.ByteLength); }
                catch (UnsupportedDocumentException ex) { throw ValidationException.For("file", ex.Message); }
            }

            var now = clock.UtcNow;
            await using var tx = await db.BeginTransactionAsync(ct);
            var doc = existing ?? Document.Create(c.ProjectId,
                string.IsNullOrWhiteSpace(c.Title) ? Path.GetFileNameWithoutExtension(c.FileName) : c.Title!,
                string.IsNullOrWhiteSpace(c.Category) ? (validation.Kind == "code" ? Document.Categories.SourceCode : Document.Categories.General) : c.Category,
                c.Description, user.UserId, now);
            var version = doc.AddVersion(c.FileName, stored.StorageKey, validation.MimeType, stored.ByteLength, stored.Sha256, user.UserId, now);
            if (existing is null) db.Documents.Add(doc);
            await db.SaveChangesAsync(ct);

            var job = await scheduler.EnqueueDocumentJobAsync(c.ProjectId, user.UserId, JobKind.Ingest, version.Id, now, ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new UploadAcceptedDto(doc.Id, version.Id, job.Id);
        }
        catch
        {
            // Compensate: remove the staged original when the SQL write fails (reconciliation also sweeps orphans).
            await files.DeleteAsync(stored.StorageKey, CancellationToken.None);
            throw;
        }
    }
}

public sealed record UpdateDocumentCommand(long ProjectId, long DocumentId, string Title, string? Category, string? Description)
    : ICommand<Unit>, IProjectScoped;

internal sealed class UpdateDocumentHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user)
    : ICommandHandler<UpdateDocumentCommand, Unit>
{
    public async Task<Unit> Handle(UpdateDocumentCommand c, CancellationToken ct)
    {
        var info = await access.EnsureAsync(c.ProjectId, ProjectPermission.UploadDocuments, ct);
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == c.DocumentId && d.ProjectId == c.ProjectId, ct)
                  ?? throw new NotFoundException("Document not found.");
        if (!DocumentRules.CanManage(info, doc, user.UserId)) throw new ForbiddenException();
        doc.UpdateMetadata(c.Title, c.Category, c.Description);
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record ReindexDocumentCommand(long ProjectId, long DocumentId) : ICommand<long>, IProjectScoped;

internal sealed class ReindexDocumentHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IClock clock, JobScheduler scheduler)
    : ICommandHandler<ReindexDocumentCommand, long>
{
    public async Task<long> Handle(ReindexDocumentCommand c, CancellationToken ct)
    {
        var info = await access.EnsureAsync(c.ProjectId, ProjectPermission.UploadDocuments, ct);
        var doc = await db.Documents.Include(d => d.Versions)
                      .FirstOrDefaultAsync(d => d.Id == c.DocumentId && d.ProjectId == c.ProjectId, ct)
                  ?? throw new NotFoundException("Document not found.");
        if (!DocumentRules.CanManage(info, doc, user.UserId)) throw new ForbiddenException();
        doc.EnsureNotRevoked();
        var version = doc.Versions.OrderByDescending(v => v.VersionNo).First();
        var kind = version.Status == DocumentStatus.Ready ? JobKind.Reindex : JobKind.Ingest;
        var job = await scheduler.EnqueueDocumentJobAsync(c.ProjectId, user.UserId, kind, version.Id, clock.UtcNow, ct);
        await db.SaveChangesAsync(ct);
        return job.Id;
    }
}

public sealed record PublishDocumentVersionCommand(long ProjectId, long DocumentId, long VersionId) : ICommand<Unit>, IProjectScoped;

internal sealed class PublishDocumentVersionHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user)
    : ICommandHandler<PublishDocumentVersionCommand, Unit>
{
    public async Task<Unit> Handle(PublishDocumentVersionCommand c, CancellationToken ct)
    {
        var info = await access.EnsureAsync(c.ProjectId, ProjectPermission.UploadDocuments, ct);
        var doc = await db.Documents.Include(d => d.Versions)
                      .FirstOrDefaultAsync(d => d.Id == c.DocumentId && d.ProjectId == c.ProjectId, ct)
                  ?? throw new NotFoundException("Document not found.");
        if (!DocumentRules.CanManage(info, doc, user.UserId)) throw new ForbiddenException();
        var v = doc.Versions.FirstOrDefault(x => x.Id == c.VersionId) ?? throw new NotFoundException("Version not found.");
        doc.Publish(v);
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record RevokeDocumentCommand(long ProjectId, long DocumentId) : ICommand<Unit>, IProjectScoped;

/// <summary>Revocation takes effect in SQL immediately; vector cleanup follows via the outbox.</summary>
internal sealed class RevokeDocumentHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IClock clock)
    : ICommandHandler<RevokeDocumentCommand, Unit>
{
    public async Task<Unit> Handle(RevokeDocumentCommand c, CancellationToken ct)
    {
        var info = await access.EnsureAsync(c.ProjectId, ProjectPermission.UploadDocuments, ct);
        var doc = await db.Documents.Include(d => d.Versions)
                      .FirstOrDefaultAsync(d => d.Id == c.DocumentId && d.ProjectId == c.ProjectId, ct)
                  ?? throw new NotFoundException("Document not found.");
        if (!DocumentRules.CanManage(info, doc, user.UserId)) throw new ForbiddenException();

        var versionIds = doc.Versions.Select(v => v.Id).ToList();
        var activeJobs = await db.Jobs.Where(j => j.ProjectId == c.ProjectId && j.DocumentVersionId != null
                && versionIds.Contains(j.DocumentVersionId.Value)
                && (j.Status == JobStatus.Pending || j.Status == JobStatus.RetryScheduled || j.Status == JobStatus.Running)
                && j.Kind != JobKind.Cleanup)
            .ToListAsync(ct);
        foreach (var j in activeJobs) j.RequestCancel(clock.UtcNow);

        doc.Revoke(clock.UtcNow);
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}
