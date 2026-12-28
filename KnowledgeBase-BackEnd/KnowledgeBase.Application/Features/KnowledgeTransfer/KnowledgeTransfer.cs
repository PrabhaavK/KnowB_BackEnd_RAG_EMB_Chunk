using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Features.Workflows;
using KnowledgeBase.Application.Rag;
using KnowledgeBase.Application.Security;
using KnowledgeBase.Application.Services;
using KnowledgeBase.Domain.Entities.Documents;
using KnowledgeBase.Domain.Entities.KnowledgeTransfer;
using KnowledgeBase.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Application.Features.KnowledgeTransfer;

// ───────────── DTOs ─────────────

public sealed record KtSessionListItemDto(long Id, string Title, DateTime StartUtc, DateTime EndUtc, string Status, Guid HostUserId,
    string HostName, int ParticipantCount, string? TranscriptStatus, string? SummaryStatus);

public sealed record ParticipantDto(Guid UserId, string DisplayName, string Email, string AttendanceStatus);

public sealed record TranscriptDto(long Id, int RevisionNo, string Status, long DocumentVersionId, string? ReviewedBy,
    DateTime? ReviewedUtc, DateTime CreatedUtc, long ByteLength, string VersionStatus);

public sealed record SessionArtifactDto(long ArtifactId, string Title, string Status, int RevisionNo);

public sealed record KtSessionDetailDto(long Id, long ProjectId, string Title, string? Agenda, DateTime StartUtc, DateTime EndUtc,
    string Status, Guid HostUserId, string HostName, IReadOnlyList<ParticipantDto> Participants, IReadOnlyList<TranscriptDto> Transcripts,
    IReadOnlyList<SessionArtifactDto> Summaries, IReadOnlyList<long> ActiveSummaryRunIds);

public sealed record TranscriptContentDto(long Id, long SessionId, int RevisionNo, string Status, string Text,
    IReadOnlyList<SensitiveContentScanner.Finding> Findings);

public sealed record TranscriptSavedDto(long TranscriptId, int RevisionNo, IReadOnlyList<SensitiveContentScanner.Finding> Findings);

internal static class KtQueries
{
    public static string SessionMarker(long sessionId) => $"\"sessionId\":{sessionId},";
}

// ───────────── Queries ─────────────

public sealed record ListKtSessionsQuery(long ProjectId, ListRequest List) : IQuery<PagedResult<KtSessionListItemDto>>, IProjectScoped;

internal sealed class KtSessionRow
{
    public long Id { get; init; }
    public string Title { get; init; } = "";
    public DateTime StartUtc { get; init; }
    public DateTime EndUtc { get; init; }
    public KtSessionStatus Status { get; init; }
    public Guid HostUserId { get; init; }
    public int ParticipantCount { get; init; }
    public ReviewStatus? TranscriptStatus { get; init; }
}

internal sealed class ListKtSessionsHandler(IApplicationDbContext db, IProjectAccess access, IUserDirectory users)
    : IQueryHandler<ListKtSessionsQuery, PagedResult<KtSessionListItemDto>>
{
    internal static readonly ListSpec<KtSessionRow> Spec = new ListSpec<KtSessionRow>()
        .Column("title", x => x.Title).Column("startUtc", x => x.StartUtc).Column("endUtc", x => x.EndUtc).Column("status", x => x.Status)
        .Column("participantCount", x => x.ParticipantCount).Column("transcriptStatus", x => x.TranscriptStatus)
        .Searchable(x => x.Title)
        .DefaultSort("-startUtc");

    public async Task<PagedResult<KtSessionListItemDto>> Handle(ListKtSessionsQuery q, CancellationToken ct)
    {
        await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var query = db.KtSessions.AsNoTracking().Where(s => s.ProjectId == q.ProjectId)
            .Select(s => new KtSessionRow
            {
                Id = s.Id, Title = s.Title, StartUtc = s.StartUtc, EndUtc = s.EndUtc, Status = s.Status, HostUserId = s.HostUserId,
                ParticipantCount = s.Participants.Count,
                TranscriptStatus = s.Transcripts.OrderByDescending(t => t.RevisionNo).Select(t => (ReviewStatus?)t.Status).FirstOrDefault()
            });
        var page = await Spec.ToPageAsync(query, q.List, ct);

        var summaryRuns = await db.WorkflowRuns.AsNoTracking()
            .Where(r => r.ProjectId == q.ProjectId && r.Kind == WorkflowKind.KtSummary)
            .Select(r => new { r.Id, r.InputJson, r.Status }).ToListAsync(ct);
        var runIds = summaryRuns.Select(r => r.Id).ToList();
        var artifacts = await db.GeneratedArtifacts.AsNoTracking().Where(a => runIds.Contains(a.WorkflowRunId))
            .Select(a => new { a.WorkflowRunId, a.Status }).ToListAsync(ct);

        var names = await users.GetUsersAsync(page.Items.Select(r => r.HostUserId), ct);
        return page.Map(r =>
        {
            var marker = KtQueries.SessionMarker(r.Id);
            var runs = summaryRuns.Where(x => x.InputJson.Contains(marker)).OrderByDescending(x => x.Id).ToList();
            var art = runs.Select(x => artifacts.FirstOrDefault(a => a.WorkflowRunId == x.Id)).FirstOrDefault(a => a is not null);
            var summaryStatus = art?.Status.ToString() ?? (runs.Any(x => x.Status is WorkflowStatus.Pending or WorkflowStatus.Running) ? "Generating" : null);
            return new KtSessionListItemDto(r.Id, r.Title, r.StartUtc, r.EndUtc, r.Status.ToString(), r.HostUserId,
                names.GetValueOrDefault(r.HostUserId)?.DisplayName ?? "Unknown", r.ParticipantCount, r.TranscriptStatus?.ToString(), summaryStatus);
        });
    }
}

public sealed record GetKtSessionQuery(long ProjectId, long SessionId) : IQuery<KtSessionDetailDto>, IProjectScoped;

internal sealed class GetKtSessionHandler(IApplicationDbContext db, IProjectAccess access, IUserDirectory users)
    : IQueryHandler<GetKtSessionQuery, KtSessionDetailDto>
{
    public async Task<KtSessionDetailDto> Handle(GetKtSessionQuery q, CancellationToken ct)
    {
        await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var s = await db.KtSessions.AsNoTracking().Include(x => x.Participants).Include(x => x.Transcripts)
                    .FirstOrDefaultAsync(x => x.Id == q.SessionId && x.ProjectId == q.ProjectId, ct)
                ?? throw new NotFoundException("Session not found.");

        var versionIds = s.Transcripts.Select(t => t.DocumentVersionId).ToList();
        var versions = await db.DocumentVersions.AsNoTracking().Where(v => versionIds.Contains(v.Id))
            .Select(v => new { v.Id, v.ByteLength, v.CreatedUtc, v.Status }).ToDictionaryAsync(v => v.Id, ct);

        var marker = KtQueries.SessionMarker(s.Id);
        var runs = await db.WorkflowRuns.AsNoTracking()
            .Where(r => r.ProjectId == q.ProjectId && r.Kind == WorkflowKind.KtSummary && r.InputJson.Contains(marker))
            .Select(r => new { r.Id, r.Status }).ToListAsync(ct);
        var runIds = runs.Select(r => r.Id).ToList();
        var summaries = await db.GeneratedArtifacts.AsNoTracking().Where(a => runIds.Contains(a.WorkflowRunId))
            .OrderByDescending(a => a.Id)
            .Select(a => new SessionArtifactDto(a.Id, a.Title, a.Status.ToString(), a.RevisionNo)).ToListAsync(ct);

        var userIds = s.Participants.Select(p => p.UserId).Append(s.HostUserId)
            .Concat(s.Transcripts.Where(t => t.ReviewedByUserId != null).Select(t => t.ReviewedByUserId!.Value));
        var names = await users.GetUsersAsync(userIds, ct);

        return new KtSessionDetailDto(s.Id, s.ProjectId, s.Title, s.Agenda, s.StartUtc, s.EndUtc, s.Status.ToString(), s.HostUserId,
            names.GetValueOrDefault(s.HostUserId)?.DisplayName ?? "Unknown",
            s.Participants.Select(p => new ParticipantDto(p.UserId, names.GetValueOrDefault(p.UserId)?.DisplayName ?? "Unknown",
                names.GetValueOrDefault(p.UserId)?.Email ?? "", p.AttendanceStatus.ToString())).ToList(),
            s.Transcripts.OrderByDescending(t => t.RevisionNo).Select(t =>
            {
                var v = versions.GetValueOrDefault(t.DocumentVersionId);
                return new TranscriptDto(t.Id, t.RevisionNo, t.Status.ToString(), t.DocumentVersionId,
                    t.ReviewedByUserId is { } r ? names.GetValueOrDefault(r)?.DisplayName : null, t.ReviewedUtc,
                    v?.CreatedUtc ?? DateTime.MinValue, v?.ByteLength ?? 0, v?.Status.ToString() ?? "Pending");
            }).ToList(),
            summaries,
            runs.Where(r => r.Status is WorkflowStatus.Pending or WorkflowStatus.Running).Select(r => r.Id).ToList());
    }
}

public sealed record GetTranscriptQuery(long ProjectId, long TranscriptId) : IQuery<TranscriptContentDto>, IProjectScoped;

internal sealed class GetTranscriptHandler(IApplicationDbContext db, IProjectAccess access, TextDocumentWriter text)
    : IQueryHandler<GetTranscriptQuery, TranscriptContentDto>
{
    public async Task<TranscriptContentDto> Handle(GetTranscriptQuery q, CancellationToken ct)
    {
        await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var t = await db.Transcripts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == q.TranscriptId && x.ProjectId == q.ProjectId, ct)
                ?? throw new NotFoundException("Transcript not found.");
        var v = await db.DocumentVersions.AsNoTracking().FirstAsync(x => x.Id == t.DocumentVersionId, ct);
        var content = await text.ReadTextAsync(v.StorageKey, ct);
        return new TranscriptContentDto(t.Id, t.SessionId, t.RevisionNo, t.Status.ToString(), content, SensitiveContentScanner.Scan(content));
    }
}

// ───────────── Commands ─────────────

public sealed record SaveKtSessionCommand(long ProjectId, long? SessionId, string Title, string? Agenda, DateTime StartUtc, DateTime EndUtc,
    Guid? HostUserId, IReadOnlyList<Guid> ParticipantIds, bool Schedule) : ICommand<long>, IProjectScoped;

internal sealed class SaveKtSessionHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user)
    : ICommandHandler<SaveKtSessionCommand, long>
{
    public async Task<long> Handle(SaveKtSessionCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageKt, ct);
        var host = c.HostUserId ?? user.UserId;
        var memberIds = await db.ProjectMembers.Where(m => m.ProjectId == c.ProjectId && m.IsActive).Select(m => m.UserId).ToListAsync(ct);
        if (!memberIds.Contains(host)) throw ValidationException.For("hostUserId", "The presenter must be an active project member.");
        var invalid = c.ParticipantIds.Where(id => !memberIds.Contains(id)).ToList();
        if (invalid.Count > 0) throw ValidationException.For("participantIds", "All participants must be active project members.");

        KtSession session;
        if (c.SessionId is { } id)
        {
            session = await db.KtSessions.Include(s => s.Participants).FirstOrDefaultAsync(s => s.Id == id && s.ProjectId == c.ProjectId, ct)
                      ?? throw new NotFoundException("Session not found.");
            session.Update(c.Title, c.Agenda, c.StartUtc.ToUniversalTime(), c.EndUtc.ToUniversalTime(), host);
            if (c.Schedule && session.Status == KtSessionStatus.Draft) session.Schedule();
        }
        else
        {
            session = KtSession.Create(c.ProjectId, host, c.Title, c.Agenda, c.StartUtc.ToUniversalTime(), c.EndUtc.ToUniversalTime(), c.Schedule);
            db.KtSessions.Add(session);
        }
        session.SetParticipants(c.ParticipantIds);
        await db.SaveChangesAsync(ct);
        return session.Id;
    }
}

public sealed record ChangeKtSessionStatusCommand(long ProjectId, long SessionId, string Action) : ICommand<Unit>, IProjectScoped;

internal sealed class ChangeKtSessionStatusHandler(IApplicationDbContext db, IProjectAccess access)
    : ICommandHandler<ChangeKtSessionStatusCommand, Unit>
{
    public async Task<Unit> Handle(ChangeKtSessionStatusCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageKt, ct);
        var s = await db.KtSessions.FirstOrDefaultAsync(x => x.Id == c.SessionId && x.ProjectId == c.ProjectId, ct)
                ?? throw new NotFoundException("Session not found.");
        switch (c.Action.ToLowerInvariant())
        {
            case "schedule": s.Schedule(); break;
            case "complete": s.Complete(); break;
            case "cancel": s.Cancel(); break;
            default: throw ValidationException.For("action", "Action must be schedule, complete or cancel.");
        }
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record SetAttendanceCommand(long ProjectId, long SessionId, Guid UserId, string Status) : ICommand<Unit>, IProjectScoped;

internal sealed class SetAttendanceHandler(IApplicationDbContext db, IProjectAccess access) : ICommandHandler<SetAttendanceCommand, Unit>
{
    public async Task<Unit> Handle(SetAttendanceCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageKt, ct);
        if (!Enum.TryParse<AttendanceStatus>(c.Status, true, out var status)) throw ValidationException.For("status", "Unknown attendance status.");
        var s = await db.KtSessions.Include(x => x.Participants).FirstOrDefaultAsync(x => x.Id == c.SessionId && x.ProjectId == c.ProjectId, ct)
                ?? throw new NotFoundException("Session not found.");
        s.SetAttendance(c.UserId, status);
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record SaveTranscriptCommand(long ProjectId, long SessionId, string Text) : ICommand<TranscriptSavedDto>, IProjectScoped;

internal sealed class SaveTranscriptHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IClock clock, TextDocumentWriter writer)
    : ICommandHandler<SaveTranscriptCommand, TranscriptSavedDto>
{
    public async Task<TranscriptSavedDto> Handle(SaveTranscriptCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageKt, ct);
        if (string.IsNullOrWhiteSpace(c.Text) || c.Text.Length < 20) throw ValidationException.For("text", "Transcript text is too short.");
        if (c.Text.Length > 2_000_000) throw ValidationException.For("text", "Transcript exceeds 2,000,000 characters.");
        var s = await db.KtSessions.Include(x => x.Transcripts).FirstOrDefaultAsync(x => x.Id == c.SessionId && x.ProjectId == c.ProjectId, ct)
                ?? throw new NotFoundException("Session not found.");

        var now = clock.UtcNow;
        var revision = s.Transcripts.Count == 0 ? 1 : s.Transcripts.Max(t => t.RevisionNo) + 1;
        await using var tx = await db.BeginTransactionAsync(ct);
        var (_, version) = await writer.CreateAsync(c.ProjectId, $"KT transcript – {s.Title} (r{revision})", Document.Categories.Transcript,
            $"kt-session-{s.Id}-transcript-r{revision}.txt", c.Text.Replace("\r\n", "\n"), user.UserId, now, ct);
        await db.SaveChangesAsync(ct);
        var transcript = s.AddTranscript(version.Id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new TranscriptSavedDto(transcript.Id, transcript.RevisionNo, SensitiveContentScanner.Scan(c.Text));
    }
}

public sealed record ReviewTranscriptCommand(long ProjectId, long TranscriptId, bool Approve) : ICommand<long?>, IProjectScoped;

/// <summary>Only an approved transcript is published for retrieval (ingest job queued on approval).</summary>
internal sealed class ReviewTranscriptHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IClock clock, JobScheduler scheduler)
    : ICommandHandler<ReviewTranscriptCommand, long?>
{
    public async Task<long?> Handle(ReviewTranscriptCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ReviewContent, ct);
        var t = await db.Transcripts.FirstOrDefaultAsync(x => x.Id == c.TranscriptId && x.ProjectId == c.ProjectId, ct)
                ?? throw new NotFoundException("Transcript not found.");
        var now = clock.UtcNow;
        if (!c.Approve)
        {
            t.Reject(user.UserId, now);
            await db.SaveChangesAsync(ct);
            return null;
        }
        t.Approve(user.UserId, now);
        var job = await scheduler.EnqueueDocumentJobAsync(c.ProjectId, user.UserId, JobKind.Ingest, t.DocumentVersionId, now, ct);
        await db.SaveChangesAsync(ct);
        return job.Id;
    }
}

public sealed record GenerateKtSummaryCommand(long ProjectId, long SessionId) : ICommand<WorkflowStartedDto>, IProjectScoped;

internal sealed class GenerateKtSummaryHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, WorkflowLauncher launcher)
    : ICommandHandler<GenerateKtSummaryCommand, WorkflowStartedDto>
{
    public async Task<WorkflowStartedDto> Handle(GenerateKtSummaryCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.GenerateContent, ct);
        var transcript = await db.Transcripts.AsNoTracking()
            .Where(t => t.SessionId == c.SessionId && t.ProjectId == c.ProjectId && t.Status != ReviewStatus.Rejected)
            .OrderByDescending(t => t.Status == ReviewStatus.Approved).ThenByDescending(t => t.RevisionNo)
            .FirstOrDefaultAsync(ct)
            ?? throw ValidationException.For("transcript", "Add a transcript before generating a summary.");
        return await launcher.LaunchAsync(c.ProjectId, user.UserId, WorkflowKind.KtSummary, new KtSummaryInput(c.SessionId, transcript.Id), ct);
    }
}
