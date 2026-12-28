using KnowledgeBase.Domain.Common;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.Exceptions;

namespace KnowledgeBase.Domain.Entities.Assessments;

/// <summary>Learner submission (learn.Attempts).</summary>
public sealed class Attempt : AggregateRoot<long>, IProjectOwned, IHasRowVersion
{
    private readonly List<AttemptAnswer> _answers = new();

    private Attempt() { }

    public long ProjectId { get; private set; }
    public long AssessmentId { get; private set; }
    public Guid UserId { get; private set; }
    public AttemptStatus Status { get; private set; }
    public DateTime StartedUtc { get; private set; }
    public DateTime? SubmittedUtc { get; private set; }
    public decimal? ScorePercent { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    public IReadOnlyCollection<AttemptAnswer> Answers => _answers.AsReadOnly();

    public static Attempt Start(Assessment assessment, Guid userId, DateTime nowUtc)
    {
        if (assessment.Status != AssessmentStatus.Published)
            throw new DomainRuleException("Only published assessments can be attempted.");
        return new Attempt
        {
            ProjectId = assessment.ProjectId,
            AssessmentId = assessment.Id,
            UserId = userId,
            Status = AttemptStatus.InProgress,
            StartedUtc = nowUtc
        };
    }

    /// <summary>Validate selected options, save answers and compute the server-side score atomically.</summary>
    public void CompleteAttempt(Assessment assessment, IReadOnlyDictionary<long, long> selectedOptionByQuestion, DateTime nowUtc)
    {
        if (Status != AttemptStatus.InProgress) throw new DomainRuleException("Attempt has already been submitted.");
        if (assessment.Id != AssessmentId) throw new DomainRuleException("Attempt does not belong to this assessment.");

        _answers.Clear();
        decimal awarded = 0;
        foreach (var question in assessment.Questions)
        {
            if (!selectedOptionByQuestion.TryGetValue(question.Id, out var optionId)) continue;
            var option = question.Options.FirstOrDefault(o => o.Id == optionId)
                         ?? throw new DomainRuleException($"Selected option does not belong to question {question.Ordinal}.");
            var points = option.IsCorrect ? question.MaxPoints : 0m;
            awarded += points;
            _answers.Add(AttemptAnswer.Create(ProjectId, AssessmentId, question.Id, option.Id, points));
        }

        var unknown = selectedOptionByQuestion.Keys.Except(assessment.Questions.Select(q => q.Id)).Any();
        if (unknown) throw new DomainRuleException("Answer references a question outside this assessment.");

        var total = assessment.TotalPoints;
        ScorePercent = total == 0 ? 0 : Math.Round(awarded / total * 100m, 2);
        SubmittedUtc = nowUtc;
        Status = AttemptStatus.Scored;
    }

    public bool Passed(Assessment assessment) => ScorePercent is not null && ScorePercent >= assessment.PassPercent;

    public void Cancel()
    {
        if (Status == AttemptStatus.InProgress) Status = AttemptStatus.Cancelled;
    }
}

/// <summary>Selected option and awarded points (learn.AttemptAnswers). PK(AttemptId, QuestionId).</summary>
public sealed class AttemptAnswer : IProjectOwned
{
    private AttemptAnswer() { }

    public long ProjectId { get; private set; }
    public long AssessmentId { get; private set; }
    public long AttemptId { get; private set; }
    public long QuestionId { get; private set; }
    public long OptionId { get; private set; }
    public decimal? AwardedPoints { get; private set; }

    internal static AttemptAnswer Create(long projectId, long assessmentId, long questionId, long optionId, decimal points) => new()
    {
        ProjectId = projectId,
        AssessmentId = assessmentId,
        QuestionId = questionId,
        OptionId = optionId,
        AwardedPoints = points
    };
}
