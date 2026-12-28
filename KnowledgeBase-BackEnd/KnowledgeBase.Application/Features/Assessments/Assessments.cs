using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Features.Workflows;
using KnowledgeBase.Application.Security;
using KnowledgeBase.Application.Services;
using KnowledgeBase.Domain.Entities.Assessments;
using KnowledgeBase.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Application.Features.Assessments;

// ───────────── DTOs ─────────────

public sealed record AssessmentListItemDto(long Id, string Title, string Status, int RevisionNo, int QuestionCount, decimal PassPercent,
    DateTime CreatedUtc, int MyAttempts, decimal? MyBestScore, long? MyLastAttemptId, long? InProgressAttemptId);

public sealed record OptionDto(long Id, int Ordinal, string Text, bool? IsCorrect);

public sealed record QuestionDto(long Id, int Ordinal, string Prompt, decimal MaxPoints, string? Explanation,
    IReadOnlyList<OptionDto> Options, CitationDto? Source);

/// <summary>Author view includes the answer key; learner view (<see cref="IncludesAnswers"/> = false) never does.</summary>
public sealed record AssessmentDetailDto(long Id, long ProjectId, string Title, string Status, int RevisionNo, decimal PassPercent,
    long? PreviousAssessmentId, DateTime CreatedUtc, bool IncludesAnswers, bool CanEdit, IReadOnlyList<QuestionDto> Questions);

public sealed record AttemptQuestionResultDto(long QuestionId, int Ordinal, string Prompt, long? SelectedOptionId, long CorrectOptionId,
    bool IsCorrect, decimal AwardedPoints, decimal MaxPoints, string? Explanation, IReadOnlyList<OptionDto> Options, CitationDto? Source);

public sealed record AttemptResultDto(long AttemptId, long AssessmentId, string AssessmentTitle, Guid UserId, string Status,
    decimal? ScorePercent, decimal PassPercent, bool Passed, DateTime StartedUtc, DateTime? SubmittedUtc,
    IReadOnlyList<AttemptQuestionResultDto> Questions, IReadOnlyList<CitationDto> SourcesToReview);

public sealed record QuestionInput(string Prompt, decimal MaxPoints, string? Explanation, IReadOnlyList<OptionInput> Options, long? SourceChunkId);

public sealed record OptionInput(string Text, bool IsCorrect);

public sealed record AnswerInput(long QuestionId, long OptionId);

// ───────────── Queries ─────────────

public sealed record ListAssessmentsQuery(long ProjectId, ListRequest List) : IQuery<PagedResult<AssessmentListItemDto>>, IProjectScoped;

internal sealed class AssessmentRow
{
    public long Id { get; init; }
    public string Title { get; init; } = "";
    public AssessmentStatus Status { get; init; }
    public int RevisionNo { get; init; }
    public int QuestionCount { get; init; }
    public decimal PassPercent { get; init; }
    public DateTime CreatedUtc { get; init; }
    public int MyAttempts { get; init; }
    public decimal? MyBestScore { get; init; }
    public long? MyLastAttemptId { get; init; }
    public long? InProgressAttemptId { get; init; }
}

internal sealed class ListAssessmentsHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user)
    : IQueryHandler<ListAssessmentsQuery, PagedResult<AssessmentListItemDto>>
{
    internal static readonly ListSpec<AssessmentRow> Spec = new ListSpec<AssessmentRow>()
        .Column("title", x => x.Title).Column("status", x => x.Status).Column("revisionNo", x => x.RevisionNo)
        .Column("questionCount", x => x.QuestionCount).Column("passPercent", x => x.PassPercent).Column("createdUtc", x => x.CreatedUtc)
        .Column("myAttempts", x => x.MyAttempts).Column("myBestScore", x => x.MyBestScore)
        .Searchable(x => x.Title)
        .DefaultSort("-createdUtc");

    public async Task<PagedResult<AssessmentListItemDto>> Handle(ListAssessmentsQuery q, CancellationToken ct)
    {
        var info = await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var uid = user.UserId;
        var query = db.Assessments.AsNoTracking().Where(a => a.ProjectId == q.ProjectId);
        if (!info.Has(ProjectPermission.ManageAssessments)) query = query.Where(a => a.Status == AssessmentStatus.Published);
        var rows = query.Select(a => new AssessmentRow
        {
            Id = a.Id, Title = a.Title, Status = a.Status, RevisionNo = a.RevisionNo, QuestionCount = a.Questions.Count,
            PassPercent = a.PassPercent, CreatedUtc = a.CreatedUtc,
            MyAttempts = db.Attempts.Count(t => t.AssessmentId == a.Id && t.UserId == uid && t.Status == AttemptStatus.Scored),
            MyBestScore = db.Attempts.Where(t => t.AssessmentId == a.Id && t.UserId == uid && t.Status == AttemptStatus.Scored).Max(t => t.ScorePercent),
            MyLastAttemptId = db.Attempts.Where(t => t.AssessmentId == a.Id && t.UserId == uid && t.Status == AttemptStatus.Scored)
                .OrderByDescending(t => t.Id).Select(t => (long?)t.Id).FirstOrDefault(),
            InProgressAttemptId = db.Attempts.Where(t => t.AssessmentId == a.Id && t.UserId == uid && t.Status == AttemptStatus.InProgress)
                .Select(t => (long?)t.Id).FirstOrDefault()
        });
        var page = await Spec.ToPageAsync(rows, q.List, ct);
        return page.Map(a => new AssessmentListItemDto(a.Id, a.Title, a.Status.ToString(), a.RevisionNo, a.QuestionCount, a.PassPercent,
            a.CreatedUtc, a.MyAttempts, a.MyBestScore, a.MyLastAttemptId, a.InProgressAttemptId));
    }
}

public sealed record GetAssessmentQuery(long ProjectId, long AssessmentId) : IQuery<AssessmentDetailDto>, IProjectScoped;

internal sealed class GetAssessmentHandler(IApplicationDbContext db, IProjectAccess access, CitationBuilder citations)
    : IQueryHandler<GetAssessmentQuery, AssessmentDetailDto>
{
    public async Task<AssessmentDetailDto> Handle(GetAssessmentQuery q, CancellationToken ct)
    {
        var info = await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var a = await db.Assessments.AsNoTracking().Include(x => x.Questions).ThenInclude(x => x.Options)
                    .FirstOrDefaultAsync(x => x.Id == q.AssessmentId && x.ProjectId == q.ProjectId, ct)
                ?? throw new NotFoundException("Assessment not found.");
        var author = info.Has(ProjectPermission.ManageAssessments);
        if (!author && a.Status != AssessmentStatus.Published) throw new NotFoundException("Assessment not found.");

        var sources = author
            ? await citations.BuildAsync(q.ProjectId, a.Questions.Where(x => x.SourceChunkId != null).Select(x => (x.Ordinal, x.SourceChunkId!.Value, (decimal?)null)), ct)
            : new Dictionary<long, CitationDto>();
        var questions = a.Questions.OrderBy(x => x.Ordinal).Select(x => new QuestionDto(x.Id, x.Ordinal, x.Prompt, x.MaxPoints,
            author ? x.Explanation : null,
            x.Options.OrderBy(o => o.Ordinal).Select(o => new OptionDto(o.Id, o.Ordinal, o.Text, author ? o.IsCorrect : null)).ToList(),
            author && x.SourceChunkId is { } sc ? sources.GetValueOrDefault(sc) : null)).ToList();
        return new AssessmentDetailDto(a.Id, a.ProjectId, a.Title, a.Status.ToString(), a.RevisionNo, a.PassPercent, a.PreviousAssessmentId,
            a.CreatedUtc, author, author && a.Status == AssessmentStatus.Draft, questions);
    }
}

public sealed record GetAttemptResultQuery(long ProjectId, long AttemptId) : IQuery<AttemptResultDto>, IProjectScoped;

/// <summary>Answer keys are revealed only after the attempt is scored, to the learner or an authorized reviewer.</summary>
internal sealed class GetAttemptResultHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, CitationBuilder citations)
    : IQueryHandler<GetAttemptResultQuery, AttemptResultDto>
{
    public async Task<AttemptResultDto> Handle(GetAttemptResultQuery q, CancellationToken ct)
    {
        var info = await access.EnsureAsync(q.ProjectId, ProjectPermission.View, ct);
        var attempt = await db.Attempts.AsNoTracking().Include(x => x.Answers)
                          .FirstOrDefaultAsync(x => x.Id == q.AttemptId && x.ProjectId == q.ProjectId, ct)
                      ?? throw new NotFoundException("Attempt not found.");
        if (attempt.UserId != user.UserId && !info.Has(ProjectPermission.ManageAssessments)) throw new NotFoundException("Attempt not found.");
        if (attempt.Status != AttemptStatus.Scored) throw new ConflictException("This attempt has not been submitted yet.");

        var a = await db.Assessments.AsNoTracking().Include(x => x.Questions).ThenInclude(x => x.Options)
            .FirstAsync(x => x.Id == attempt.AssessmentId, ct);
        var sources = await citations.BuildAsync(q.ProjectId, a.Questions.Where(x => x.SourceChunkId != null)
            .Select(x => (x.Ordinal, x.SourceChunkId!.Value, (decimal?)null)), ct);

        var results = a.Questions.OrderBy(x => x.Ordinal).Select(x =>
        {
            var ans = attempt.Answers.FirstOrDefault(r => r.QuestionId == x.Id);
            var correct = x.Options.First(o => o.IsCorrect);
            return new AttemptQuestionResultDto(x.Id, x.Ordinal, x.Prompt, ans?.OptionId, correct.Id, ans?.OptionId == correct.Id,
                ans?.AwardedPoints ?? 0, x.MaxPoints, x.Explanation,
                x.Options.OrderBy(o => o.Ordinal).Select(o => new OptionDto(o.Id, o.Ordinal, o.Text, o.IsCorrect)).ToList(),
                x.SourceChunkId is { } sc ? sources.GetValueOrDefault(sc) : null);
        }).ToList();

        var review = results.Where(r => !r.IsCorrect && r.Source is { Available: true }).Select(r => r.Source!)
            .GroupBy(s => s.DocumentId).Select(g => g.First()).ToList();
        return new AttemptResultDto(attempt.Id, a.Id, a.Title, attempt.UserId, attempt.Status.ToString(), attempt.ScorePercent, a.PassPercent,
            attempt.Passed(a), attempt.StartedUtc, attempt.SubmittedUtc, results, review);
    }
}

// ───────────── Commands ─────────────

public sealed record GenerateAssessmentCommand(long ProjectId, string Title, string? Topic, IReadOnlyList<long>? SourceDocumentIds,
    int QuestionCount, decimal PassPercent) : ICommand<WorkflowStartedDto>, IProjectScoped;

internal sealed class GenerateAssessmentHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, WorkflowLauncher launcher)
    : ICommandHandler<GenerateAssessmentCommand, WorkflowStartedDto>
{
    public async Task<WorkflowStartedDto> Handle(GenerateAssessmentCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageAssessments, ct);
        if (string.IsNullOrWhiteSpace(c.Title) || c.Title.Length > 200) throw ValidationException.For("title", "Title is required (max 200).");
        if (c.QuestionCount is < 1 or > 25) throw ValidationException.For("questionCount", "Between 1 and 25 questions.");
        if (c.PassPercent is < 0 or > 100) throw ValidationException.For("passPercent", "Pass percent must be 0–100.");
        if (!await db.Documents.AnyAsync(d => d.ProjectId == c.ProjectId && !d.IsRevoked && d.Versions.Any(v => v.IsPublished), ct))
            throw ValidationException.For("sources", "The project has no Ready documents to generate questions from.");
        return await launcher.LaunchAsync(c.ProjectId, user.UserId, WorkflowKind.Assessment,
            new AssessmentInput(c.Title.Trim(), c.Topic, c.SourceDocumentIds, c.QuestionCount, c.PassPercent), ct);
    }
}

public sealed record CreateAssessmentCommand(long ProjectId, string Title, decimal PassPercent) : ICommand<long>, IProjectScoped;

internal sealed class CreateAssessmentHandler(IApplicationDbContext db, IProjectAccess access, IClock clock) : ICommandHandler<CreateAssessmentCommand, long>
{
    public async Task<long> Handle(CreateAssessmentCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageAssessments, ct);
        var a = Assessment.CreateDraft(c.ProjectId, c.Title, c.PassPercent, clock.UtcNow);
        db.Assessments.Add(a);
        await db.SaveChangesAsync(ct);
        return a.Id;
    }
}

internal static class AssessmentLoader
{
    public static async Task<Assessment> LoadAsync(IApplicationDbContext db, long projectId, long id, CancellationToken ct) =>
        await db.Assessments.Include(x => x.Questions).ThenInclude(x => x.Options)
            .FirstOrDefaultAsync(x => x.Id == id && x.ProjectId == projectId, ct)
        ?? throw new NotFoundException("Assessment not found.");

    public static IReadOnlyList<(string Text, bool IsCorrect)> Options(QuestionInput q) => q.Options.Select(o => (o.Text, o.IsCorrect)).ToList();
}

public sealed record UpdateAssessmentDetailsCommand(long ProjectId, long AssessmentId, string Title, decimal PassPercent) : ICommand<Unit>, IProjectScoped;

internal sealed class UpdateAssessmentDetailsHandler(IApplicationDbContext db, IProjectAccess access) : ICommandHandler<UpdateAssessmentDetailsCommand, Unit>
{
    public async Task<Unit> Handle(UpdateAssessmentDetailsCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageAssessments, ct);
        var a = await AssessmentLoader.LoadAsync(db, c.ProjectId, c.AssessmentId, ct);
        a.UpdateDetails(c.Title, c.PassPercent);
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record AddQuestionCommand(long ProjectId, long AssessmentId, QuestionInput Question) : ICommand<long>, IProjectScoped;

internal sealed class AddQuestionHandler(IApplicationDbContext db, IProjectAccess access) : ICommandHandler<AddQuestionCommand, long>
{
    public async Task<long> Handle(AddQuestionCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageAssessments, ct);
        var a = await AssessmentLoader.LoadAsync(db, c.ProjectId, c.AssessmentId, ct);
        if (c.Question.SourceChunkId is { } sc && !await db.DocumentChunks.AnyAsync(x => x.Id == sc && x.ProjectId == c.ProjectId, ct))
            throw ValidationException.For("sourceChunkId", "Source must belong to this project.");
        var q = a.AddQuestion(c.Question.Prompt, c.Question.MaxPoints, c.Question.SourceChunkId, c.Question.Explanation, AssessmentLoader.Options(c.Question));
        await db.SaveChangesAsync(ct);
        return q.Id;
    }
}

public sealed record UpdateQuestionCommand(long ProjectId, long AssessmentId, long QuestionId, QuestionInput Question) : ICommand<Unit>, IProjectScoped;

internal sealed class UpdateQuestionHandler(IApplicationDbContext db, IProjectAccess access) : ICommandHandler<UpdateQuestionCommand, Unit>
{
    public async Task<Unit> Handle(UpdateQuestionCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageAssessments, ct);
        var a = await AssessmentLoader.LoadAsync(db, c.ProjectId, c.AssessmentId, ct);
        a.UpdateQuestion(c.QuestionId, c.Question.Prompt, c.Question.MaxPoints, c.Question.Explanation, AssessmentLoader.Options(c.Question));
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record RemoveQuestionCommand(long ProjectId, long AssessmentId, long QuestionId) : ICommand<Unit>, IProjectScoped;

internal sealed class RemoveQuestionHandler(IApplicationDbContext db, IProjectAccess access) : ICommandHandler<RemoveQuestionCommand, Unit>
{
    public async Task<Unit> Handle(RemoveQuestionCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageAssessments, ct);
        var a = await AssessmentLoader.LoadAsync(db, c.ProjectId, c.AssessmentId, ct);
        a.RemoveQuestion(c.QuestionId);
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record ChangeAssessmentStatusCommand(long ProjectId, long AssessmentId, string Action) : ICommand<long>, IProjectScoped;

/// <summary>publish | archive | revise (creates a new Draft revision copying questions).</summary>
internal sealed class ChangeAssessmentStatusHandler(IApplicationDbContext db, IProjectAccess access, IClock clock)
    : ICommandHandler<ChangeAssessmentStatusCommand, long>
{
    public async Task<long> Handle(ChangeAssessmentStatusCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.ManageAssessments, ct);
        var a = await AssessmentLoader.LoadAsync(db, c.ProjectId, c.AssessmentId, ct);
        switch (c.Action.ToLowerInvariant())
        {
            case "publish": a.Publish(); break;
            case "archive": a.Archive(); break;
            case "revise":
                var copy = Assessment.CreateDraft(a.ProjectId, a.Title, a.PassPercent, clock.UtcNow, a.Id, a.RevisionNo + 1);
                foreach (var q in a.Questions.OrderBy(x => x.Ordinal))
                    copy.AddQuestion(q.Prompt, q.MaxPoints, q.SourceChunkId, q.Explanation,
                        q.Options.OrderBy(o => o.Ordinal).Select(o => (o.Text, o.IsCorrect)).ToList());
                db.Assessments.Add(copy);
                await db.SaveChangesAsync(ct);
                return copy.Id;
            default: throw ValidationException.For("action", "Action must be publish, archive or revise.");
        }
        await db.SaveChangesAsync(ct);
        return a.Id;
    }
}

public sealed record StartAttemptCommand(long ProjectId, long AssessmentId) : ICommand<long>, IProjectScoped;

internal sealed class StartAttemptHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IClock clock)
    : ICommandHandler<StartAttemptCommand, long>
{
    public async Task<long> Handle(StartAttemptCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.TakeAssessments, ct);
        var existing = await db.Attempts.Where(t => t.AssessmentId == c.AssessmentId && t.ProjectId == c.ProjectId
            && t.UserId == user.UserId && t.Status == AttemptStatus.InProgress).Select(t => (long?)t.Id).FirstOrDefaultAsync(ct);
        if (existing is not null) return existing.Value;
        var a = await db.Assessments.FirstOrDefaultAsync(x => x.Id == c.AssessmentId && x.ProjectId == c.ProjectId, ct)
                ?? throw new NotFoundException("Assessment not found.");
        var attempt = Attempt.Start(a, user.UserId, clock.UtcNow);
        db.Attempts.Add(attempt);
        await db.SaveChangesAsync(ct);
        return attempt.Id;
    }
}

public sealed record SubmitAttemptCommand(long ProjectId, long AttemptId, IReadOnlyList<AnswerInput> Answers) : ICommand<long>, IProjectScoped;

internal sealed class SubmitAttemptHandler(IApplicationDbContext db, IProjectAccess access, ICurrentUser user, IClock clock)
    : ICommandHandler<SubmitAttemptCommand, long>
{
    public async Task<long> Handle(SubmitAttemptCommand c, CancellationToken ct)
    {
        await access.EnsureAsync(c.ProjectId, ProjectPermission.TakeAssessments, ct);
        var attempt = await db.Attempts.Include(t => t.Answers).FirstOrDefaultAsync(t => t.Id == c.AttemptId && t.ProjectId == c.ProjectId, ct)
                      ?? throw new NotFoundException("Attempt not found.");
        if (attempt.UserId != user.UserId) throw new NotFoundException("Attempt not found.");
        var a = await AssessmentLoader.LoadAsync(db, c.ProjectId, attempt.AssessmentId, ct);
        var map = c.Answers.GroupBy(x => x.QuestionId).ToDictionary(g => g.Key, g => g.Last().OptionId);
        attempt.CompleteAttempt(a, map, clock.UtcNow);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new ConflictException("This attempt was already submitted."); }
        return attempt.Id;
    }
}
