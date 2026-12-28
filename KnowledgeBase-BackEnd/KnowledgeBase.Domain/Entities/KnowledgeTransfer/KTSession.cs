using KnowledgeBase.Domain.Common;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.Exceptions;

namespace KnowledgeBase.Domain.Entities.KnowledgeTransfer;

/// <summary>Scheduled knowledge transfer (kt.Sessions).</summary>
public sealed class KtSession : AggregateRoot<long>, IProjectOwned, IHasRowVersion
{
    private readonly List<SessionParticipant> _participants = new();
    private readonly List<Transcript> _transcripts = new();

    private KtSession() { }

    public long ProjectId { get; private set; }
    public Guid HostUserId { get; private set; }
    public string Title { get; private set; } = default!;
    public string? Agenda { get; private set; }
    public DateTime StartUtc { get; private set; }
    public DateTime EndUtc { get; private set; }
    public KtSessionStatus Status { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    public IReadOnlyCollection<SessionParticipant> Participants => _participants.AsReadOnly();
    public IReadOnlyCollection<Transcript> Transcripts => _transcripts.AsReadOnly();

    public static KtSession Create(long projectId, Guid hostUserId, string title, string? agenda, DateTime startUtc, DateTime endUtc, bool schedule)
    {
        Guard.That(endUtc > startUtc, "Session end must be after start.");
        return new KtSession
        {
            ProjectId = projectId,
            HostUserId = hostUserId,
            Title = Guard.Required(title, "Title", 200),
            Agenda = Guard.Optional(agenda, "Agenda", 20000),
            StartUtc = startUtc,
            EndUtc = endUtc,
            Status = schedule ? KtSessionStatus.Scheduled : KtSessionStatus.Draft
        };
    }

    public void Update(string title, string? agenda, DateTime startUtc, DateTime endUtc, Guid hostUserId)
    {
        EnsureEditable();
        Guard.That(endUtc > startUtc, "Session end must be after start.");
        Title = Guard.Required(title, "Title", 200);
        Agenda = Guard.Optional(agenda, "Agenda", 20000);
        StartUtc = startUtc;
        EndUtc = endUtc;
        HostUserId = hostUserId;
    }

    public void Schedule()
    {
        if (Status != KtSessionStatus.Draft) throw new DomainRuleException("Only draft sessions can be scheduled.");
        Status = KtSessionStatus.Scheduled;
    }

    public void Complete()
    {
        if (Status is KtSessionStatus.Cancelled) throw new DomainRuleException("Cancelled sessions cannot be completed.");
        Status = KtSessionStatus.Completed;
    }

    public void Cancel()
    {
        if (Status == KtSessionStatus.Completed) throw new DomainRuleException("Completed sessions cannot be cancelled.");
        Status = KtSessionStatus.Cancelled;
    }

    public void SetParticipants(IEnumerable<Guid> userIds)
    {
        EnsureEditable();
        var wanted = userIds.Distinct().ToHashSet();
        _participants.RemoveAll(p => !wanted.Contains(p.UserId));
        foreach (var id in wanted.Where(id => _participants.All(p => p.UserId != id)))
            _participants.Add(SessionParticipant.Invite(ProjectId, id));
    }

    public void SetAttendance(Guid userId, AttendanceStatus status)
    {
        var p = _participants.FirstOrDefault(x => x.UserId == userId)
                ?? throw new DomainRuleException("User is not a participant.");
        p.SetStatus(status);
    }

    public Transcript AddTranscript(long documentVersionId)
    {
        var next = _transcripts.Count == 0 ? 1 : _transcripts.Max(t => t.RevisionNo) + 1;
        var t = Transcript.Create(ProjectId, documentVersionId, next);
        _transcripts.Add(t);
        return t;
    }

    private void EnsureEditable()
    {
        if (Status is KtSessionStatus.Cancelled) throw new DomainRuleException("Cancelled sessions are read-only.");
    }
}

/// <summary>Attendance and invitation (kt.SessionParticipants). PK(SessionId, UserId).</summary>
public sealed class SessionParticipant : IProjectOwned
{
    private SessionParticipant() { }

    public long ProjectId { get; private set; }
    public long SessionId { get; private set; }
    public Guid UserId { get; private set; }
    public AttendanceStatus AttendanceStatus { get; private set; }

    internal static SessionParticipant Invite(long projectId, Guid userId) => new()
    {
        ProjectId = projectId,
        UserId = userId,
        AttendanceStatus = AttendanceStatus.Invited
    };

    internal void SetStatus(AttendanceStatus status) => AttendanceStatus = status;
}

/// <summary>Reviewed transcript versions (kt.Transcripts). Text lives in a document version.</summary>
public sealed class Transcript : Entity<long>, IProjectOwned
{
    private Transcript() { }

    public long ProjectId { get; private set; }
    public long SessionId { get; private set; }
    public long DocumentVersionId { get; private set; }
    public int RevisionNo { get; private set; }
    public ReviewStatus Status { get; private set; }
    public Guid? ReviewedByUserId { get; private set; }
    public DateTime? ReviewedUtc { get; private set; }

    internal static Transcript Create(long projectId, long documentVersionId, int revisionNo) => new()
    {
        ProjectId = projectId,
        DocumentVersionId = documentVersionId,
        RevisionNo = revisionNo,
        Status = ReviewStatus.Draft
    };

    public void Approve(Guid reviewerId, DateTime nowUtc)
    {
        if (Status != ReviewStatus.Draft) throw new DomainRuleException("Only draft transcripts can be reviewed.");
        Status = ReviewStatus.Approved;
        ReviewedByUserId = reviewerId;
        ReviewedUtc = nowUtc;
    }

    public void Reject(Guid reviewerId, DateTime nowUtc)
    {
        if (Status != ReviewStatus.Draft) throw new DomainRuleException("Only draft transcripts can be reviewed.");
        Status = ReviewStatus.Rejected;
        ReviewedByUserId = reviewerId;
        ReviewedUtc = nowUtc;
    }
}
