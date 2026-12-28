using KnowledgeBase.Domain.Entities.Assessments;
using KnowledgeBase.Domain.Entities.Documents;
using KnowledgeBase.Domain.Entities.Onboarding;
using KnowledgeBase.Domain.Entities.Operations;
using KnowledgeBase.Domain.Entities.Projects;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.Exceptions;
using KnowledgeBase.Domain.ValueObjects;
using NUnit.Framework;

namespace KnowledgeBase.Tests.Domain;

[TestFixture]
public sealed class ProjectTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);

    [Test]
    public void Create_adds_owner_membership()
    {
        var owner = Guid.NewGuid();
        var p = Project.Create("om-01", "Order Management", null, owner, Now);
        Assert.That(p.Code, Is.EqualTo("OM-01"));
        Assert.That(p.Members.Single().RoleCode, Is.EqualTo(ProjectRoleCodes.Owner));
        Assert.That(p.Members.Single().UserId, Is.EqualTo(owner));
    }

    [Test]
    public void Last_owner_cannot_be_revoked_or_demoted()
    {
        var owner = Guid.NewGuid();
        var p = Project.Create("P1", "P", null, owner, Now);
        Assert.Throws<DomainRuleException>(() => p.RevokeMember(owner, Now));
        Assert.Throws<DomainRuleException>(() => p.ChangeMemberRole(owner, ProjectRoleCodes.Viewer, Now));
    }

    [Test]
    public void Owner_can_be_revoked_when_another_owner_exists()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var p = Project.Create("P1", "P", null, a, Now);
        p.AddMember(b, ProjectRoleCodes.Owner, Now);
        p.RevokeMember(a, Now);
        Assert.That(p.OwnerUserId, Is.EqualTo(b));
        Assert.That(p.Members.Single(m => m.UserId == a).IsActive, Is.False);
    }

    [Test]
    public void Archived_project_is_read_only()
    {
        var p = Project.Create("P1", "P", null, Guid.NewGuid(), Now);
        p.Archive(Now);
        Assert.Throws<DomainRuleException>(() => p.AddMember(Guid.NewGuid(), ProjectRoleCodes.Viewer, Now));
    }

    [Test]
    public void Invalid_code_is_rejected() =>
        Assert.Throws<DomainRuleException>(() => Project.Create("bad code!", "P", null, Guid.NewGuid(), Now));
}

[TestFixture]
public sealed class DocumentTests
{
    private static readonly DateTime Now = DateTime.UtcNow;
    private static readonly byte[] Hash = new byte[32];

    [Test]
    public void Versions_are_numbered_and_only_ready_can_publish()
    {
        var d = Document.Create(1, "Architecture", null, null, Guid.NewGuid(), Now);
        var v1 = d.AddVersion("arch.pdf", "2026/12/" + new string('a', 32), "application/pdf", 10, Hash, Guid.NewGuid(), Now);
        var v2 = d.AddVersion("arch.pdf", "2026/12/" + new string('b', 32), "application/pdf", 10, Hash, Guid.NewGuid(), Now);
        Assert.That(v2.VersionNo, Is.EqualTo(2));
        Assert.Throws<DomainRuleException>(() => d.Publish(v1));

        v1.StartProcessing();
        v1.MarkReady(Now);
        d.Publish(v1);
        v2.StartProcessing();
        v2.MarkReady(Now);
        d.Publish(v2);
        Assert.That(v1.IsPublished, Is.False);
        Assert.That(v2.IsPublished, Is.True);
    }

    [Test]
    public void Revoke_unpublishes_and_blocks_processing()
    {
        var d = Document.Create(1, "Doc", null, null, Guid.NewGuid(), Now);
        var v = d.AddVersion("a.txt", "2026/12/" + new string('c', 32), "text/plain", 5, Hash, Guid.NewGuid(), Now);
        d.Revoke(Now);
        Assert.That(v.Status, Is.EqualTo(DocumentStatus.Revoked));
        Assert.Throws<DomainRuleException>(() => v.StartProcessing());
        Assert.That(d.DomainEvents.Any(e => e.GetType().Name == "DocumentRevoked"), Is.True);
    }

    [Test]
    public void File_names_are_sanitized() =>
        Assert.That(DocumentVersion.SanitizeFileName("../../etc/pass\u0001wd.txt"), Is.EqualTo("passwd.txt"));

    [Test]
    public void Source_location_label_is_readable()
    {
        var loc = new SourceLocation { Pages = [4], Heading = "Auth > JWT" };
        Assert.That(loc.ToLabel(), Is.EqualTo("p. 4 · Auth > JWT"));
        Assert.That(SourceLocation.FromJson(loc.ToJson()).Pages![0], Is.EqualTo(4));
    }
}

[TestFixture]
public sealed class AssessmentTests
{
    private static Assessment Published(out Question q1, out Question q2)
    {
        var a = Assessment.CreateDraft(1, "Basics", 50, DateTime.UtcNow);
        q1 = a.AddQuestion("Q1", 1, null, null, [("A", true), ("B", false)]);
        q2 = a.AddQuestion("Q2", 1, null, null, [("C", false), ("D", true)]);
        // In-memory entities have no database ids; assign distinct ids for matching.
        long next = 1;
        foreach (var q in a.Questions)
        {
            SetId(q, next++);
            foreach (var o in q.Options) SetId(o, next++);
        }
        a.Publish();
        return a;
    }

    private static void SetId(object entity, long id) =>
        typeof(KnowledgeBase.Domain.Common.Entity<long>).GetProperty("Id")!.SetValue(entity, id);

    [Test]
    public void Publish_requires_exactly_one_correct_option() =>
        Assert.Throws<DomainRuleException>(() => Assessment.CreateDraft(1, "x", 50, DateTime.UtcNow)
            .AddQuestion("Q", 1, null, null, [("A", true), ("B", true)]));

    [Test]
    public void Published_assessment_is_immutable()
    {
        var a = Published(out var q1, out _);
        Assert.Throws<DomainRuleException>(() => a.RemoveQuestion(q1.Id));
    }

    [Test]
    public void Score_is_computed_server_side()
    {
        var a = Published(out var q1, out var q2);
        var attempt = Attempt.Start(a, Guid.NewGuid(), DateTime.UtcNow);
        var correctQ1 = q1.Options.First(o => o.IsCorrect).Id;
        var wrongQ2 = q2.Options.First(o => !o.IsCorrect).Id;
        attempt.CompleteAttempt(a, new Dictionary<long, long> { [q1.Id] = correctQ1, [q2.Id] = wrongQ2 }, DateTime.UtcNow);
        Assert.That(attempt.ScorePercent, Is.EqualTo(50m));
        Assert.That(attempt.Passed(a), Is.True);
        Assert.Throws<DomainRuleException>(() => attempt.CompleteAttempt(a, new Dictionary<long, long>(), DateTime.UtcNow));
    }

    [Test]
    public void Editing_options_updates_in_place()
    {
        var a = Assessment.CreateDraft(1, "x", 50, DateTime.UtcNow);
        var q = a.AddQuestion("Q", 1, null, null, [("A", true), ("B", false), ("C", false)]);
        a.UpdateQuestion(q.Id, "Q2", 2, null, [("A2", false), ("B2", true)]);
        Assert.That(q.Options.Count, Is.EqualTo(2));
        Assert.That(q.Options.Single(o => o.IsCorrect).Text, Is.EqualTo("B2"));
    }
}

[TestFixture]
public sealed class PlanAndJobTests
{
    [Test]
    public void Plan_completes_when_all_tasks_done()
    {
        var plan = OnboardingPlan.CreateDraft(1, Guid.NewGuid(), "Plan", null, DateTime.UtcNow);
        plan.AddTask("Read", "Read the architecture", null);
        Assert.Throws<DomainRuleException>(() => plan.CompleteTask(0, DateTime.UtcNow));
        plan.Activate();
        plan.CompleteTask(plan.Tasks.Single().Id, DateTime.UtcNow);
        Assert.That(plan.Status, Is.EqualTo(PlanStatus.Completed));
        Assert.That(plan.ProgressPercent, Is.EqualTo(100));
    }

    [Test]
    public void Pending_job_cancels_immediately_and_can_be_retried()
    {
        var job = Job.ForDocument(1, Guid.NewGuid(), JobKind.Ingest, 10, "ingest:v10", 3, DateTime.UtcNow);
        job.RequestCancel(DateTime.UtcNow);
        Assert.That(job.Status, Is.EqualTo(JobStatus.Cancelled));
        job.Retry(DateTime.UtcNow);
        Assert.That(job.Status, Is.EqualTo(JobStatus.Pending));
        Assert.That(job.AttemptCount, Is.Zero);
    }

    [Test]
    public void Workflow_job_cannot_target_a_document() =>
        Assert.Throws<DomainRuleException>(() => Job.ForDocument(1, Guid.NewGuid(), JobKind.RunWorkflow, 1, "k", 3, DateTime.UtcNow));
}
