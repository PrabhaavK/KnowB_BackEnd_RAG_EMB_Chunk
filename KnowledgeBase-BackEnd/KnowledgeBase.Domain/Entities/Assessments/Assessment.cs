using KnowledgeBase.Domain.Common;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.Exceptions;

namespace KnowledgeBase.Domain.Entities.Assessments;

/// <summary>Versioned quiz (learn.Assessments). Published assessments are immutable.</summary>
public sealed class Assessment : AggregateRoot<long>, IProjectOwned, IHasRowVersion
{
    private readonly List<Question> _questions = new();

    private Assessment() { }

    public long ProjectId { get; private set; }
    public string Title { get; private set; } = default!;
    public long? PreviousAssessmentId { get; private set; }
    public int RevisionNo { get; private set; }
    public AssessmentStatus Status { get; private set; }
    public decimal PassPercent { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    public IReadOnlyCollection<Question> Questions => _questions.AsReadOnly();

    public static Assessment CreateDraft(long projectId, string title, decimal passPercent, DateTime nowUtc,
        long? previousAssessmentId = null, int revisionNo = 1)
    {
        Guard.That(passPercent is >= 0 and <= 100, "Pass percent must be between 0 and 100.");
        return new Assessment
        {
            ProjectId = projectId,
            Title = Guard.Required(title, "Title", 200),
            PassPercent = passPercent,
            Status = AssessmentStatus.Draft,
            CreatedUtc = nowUtc,
            PreviousAssessmentId = previousAssessmentId,
            RevisionNo = revisionNo
        };
    }

    public void UpdateDetails(string title, decimal passPercent)
    {
        EnsureDraft();
        Guard.That(passPercent is >= 0 and <= 100, "Pass percent must be between 0 and 100.");
        Title = Guard.Required(title, "Title", 200);
        PassPercent = passPercent;
    }

    public Question AddQuestion(string prompt, decimal maxPoints, long? sourceChunkId, string? explanation,
        IReadOnlyList<(string Text, bool IsCorrect)> options)
    {
        EnsureDraft();
        var ordinal = _questions.Count == 0 ? 1 : _questions.Max(q => q.Ordinal) + 1;
        var q = Question.Create(ProjectId, ordinal, prompt, maxPoints, sourceChunkId, explanation);
        q.ReplaceOptions(options);
        _questions.Add(q);
        return q;
    }

    public void UpdateQuestion(long questionId, string prompt, decimal maxPoints, string? explanation,
        IReadOnlyList<(string Text, bool IsCorrect)> options)
    {
        EnsureDraft();
        var q = FindQuestion(questionId);
        q.Update(prompt, maxPoints, explanation);
        q.ReplaceOptions(options);
    }

    public void RemoveQuestion(long questionId)
    {
        EnsureDraft();
        // Ordinals are not renumbered (gaps are fine; display order uses Ordinal) to avoid unique-index churn.
        _questions.Remove(FindQuestion(questionId));
    }

    public void Publish()
    {
        EnsureDraft();
        if (_questions.Count == 0) throw new DomainRuleException("An assessment needs at least one question.");
        foreach (var q in _questions)
        {
            if (q.Options.Count < 2) throw new DomainRuleException($"Question {q.Ordinal} needs at least two options.");
            if (q.Options.Count(o => o.IsCorrect) != 1) throw new DomainRuleException($"Question {q.Ordinal} needs exactly one correct option.");
        }
        Status = AssessmentStatus.Published;
    }

    public void Archive() => Status = AssessmentStatus.Archived;

    public decimal TotalPoints => _questions.Sum(q => q.MaxPoints);

    private Question FindQuestion(long id) =>
        _questions.FirstOrDefault(q => q.Id == id) ?? throw new DomainRuleException("Question not found in this assessment.");

    private void EnsureDraft()
    {
        if (Status != AssessmentStatus.Draft) throw new DomainRuleException("Published assessments cannot be changed; create a new revision.");
    }
}

/// <summary>Evidence-linked single-choice question (learn.Questions).</summary>
public sealed class Question : Entity<long>, IProjectOwned
{
    private readonly List<QuestionOption> _options = new();

    private Question() { }

    public long ProjectId { get; private set; }
    public long AssessmentId { get; private set; }
    public int Ordinal { get; private set; }
    public string Prompt { get; private set; } = default!;
    public decimal MaxPoints { get; private set; }
    public long? SourceChunkId { get; private set; }
    public string? Explanation { get; private set; }

    public IReadOnlyCollection<QuestionOption> Options => _options.AsReadOnly();

    internal static Question Create(long projectId, int ordinal, string prompt, decimal maxPoints, long? sourceChunkId, string? explanation)
    {
        Guard.That(maxPoints > 0, "Points must be positive.");
        return new Question
        {
            ProjectId = projectId,
            Ordinal = ordinal,
            Prompt = Guard.Required(prompt, "Question", 4000),
            MaxPoints = maxPoints,
            SourceChunkId = sourceChunkId,
            Explanation = Guard.Optional(explanation, "Explanation", 2000)
        };
    }

    internal void Update(string prompt, decimal maxPoints, string? explanation)
    {
        Guard.That(maxPoints > 0, "Points must be positive.");
        Prompt = Guard.Required(prompt, "Question", 4000);
        MaxPoints = maxPoints;
        Explanation = Guard.Optional(explanation, "Explanation", 2000);
    }

    internal void ReplaceOptions(IReadOnlyList<(string Text, bool IsCorrect)> options)
    {
        Guard.That(options.Count is >= 2 and <= 8, "A question needs between 2 and 8 options.");
        Guard.That(options.Count(o => o.IsCorrect) == 1, "Exactly one option must be correct.");
        // Update in place so (QuestionId, Ordinal) rows are reused rather than deleted and re-inserted.
        var ordered = _options.OrderBy(o => o.Ordinal).ToList();
        for (var i = 0; i < options.Count; i++)
        {
            if (i < ordered.Count) ordered[i].Update(options[i].Text, options[i].IsCorrect);
            else _options.Add(QuestionOption.Create(ProjectId, i + 1, options[i].Text, options[i].IsCorrect));
        }
        foreach (var surplus in ordered.Skip(options.Count)) _options.Remove(surplus);
    }
}

/// <summary>Answer option (learn.QuestionOptions). IsCorrect never leaves the server before submission.</summary>
public sealed class QuestionOption : Entity<long>, IProjectOwned
{
    private QuestionOption() { }

    public long ProjectId { get; private set; }
    public long QuestionId { get; private set; }
    public int Ordinal { get; private set; }
    public string Text { get; private set; } = default!;
    public bool IsCorrect { get; private set; }

    internal static QuestionOption Create(long projectId, int ordinal, string text, bool isCorrect) => new()
    {
        ProjectId = projectId,
        Ordinal = ordinal,
        Text = Guard.Required(text, "Option", 1000),
        IsCorrect = isCorrect
    };

    internal void Update(string text, bool isCorrect)
    {
        Text = Guard.Required(text, "Option", 1000);
        IsCorrect = isCorrect;
    }
}
