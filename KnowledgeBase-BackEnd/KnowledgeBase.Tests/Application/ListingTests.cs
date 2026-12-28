using KnowledgeBase.Application.Common;
using KnowledgeBase.Domain.Entities.Projects;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.Exceptions;
using NUnit.Framework;

namespace KnowledgeBase.Tests.Application;

[TestFixture]
public sealed class ListingTests
{
    private enum Sev { Low, Medium, High }

    private sealed record Row(int Id, string Title, Sev Severity, DateTime Created, int? Count, string? Note);

    private static readonly IQueryable<Row> Rows = new[]
    {
        new Row(1, "Alpha runbook", Sev.High, new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc), 5, null),
        new Row(2, "beta Guide", Sev.Low, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), null, "x"),
        new Row(3, "Gamma RUNBOOK", Sev.Medium, new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), 10, null)
    }.AsQueryable();

    private static readonly ListSpec<Row> Spec = new ListSpec<Row>()
        .Column("id", x => x.Id).Column("title", x => x.Title)
        .Column("severity", x => x.Severity, x => x.Severity == Sev.High ? 3 : x.Severity == Sev.Medium ? 2 : 1)
        .Column("created", x => x.Created).Column("count", x => x.Count).Column("note", x => x.Note)
        .Searchable(x => x.Title, x => x.Note)
        .DefaultSort("-id");

    private static int[] Ids(ListRequest r) => Spec.ToPageAsync(Rows, r, CancellationToken.None).GetAwaiter().GetResult().Items.Select(i => i.Id).ToArray();

    [Test] public void Default_sort_applies() => Assert.That(Ids(new()), Is.EqualTo(new[] { 3, 2, 1 }));

    [Test] public void Search_is_case_insensitive() => Assert.That(Ids(new(Search: "runbook")), Is.EqualTo(new[] { 3, 1 }));

    [Test] public void Custom_sort_key_orders_by_rank() => Assert.That(Ids(new(Sort: "-severity")), Is.EqualTo(new[] { 1, 3, 2 }));

    [Test] public void Numeric_filter_on_nullable() => Assert.That(Ids(new(Filters: ["count:gt:4"])), Is.EqualTo(new[] { 3, 1 }));

    [Test] public void In_filter_parses_enums_case_insensitively() => Assert.That(Ids(new(Filters: ["severity:in:low|HIGH"])), Is.EqualTo(new[] { 2, 1 }));

    [Test] public void Date_filter() => Assert.That(Ids(new(Filters: ["created:gte:2026-02-01"])), Is.EqualTo(new[] { 3, 2 }));

    [Test] public void Null_filter() => Assert.That(Ids(new(Filters: ["note:isnull"])), Is.EqualTo(new[] { 3, 1 }));

    [Test]
    public void Paging_reports_totals()
    {
        var page = Spec.ToPageAsync(Rows, new ListRequest(Page: 2, PageSize: 2), CancellationToken.None).GetAwaiter().GetResult();
        Assert.Multiple(() =>
        {
            Assert.That(page.Items.Select(i => i.Id), Is.EqualTo(new[] { 1 }));
            Assert.That(page.Total, Is.EqualTo(3));
            Assert.That(page.TotalPages, Is.EqualTo(2));
        });
    }

    [TestCase("sort", "secret")]
    [TestCase("filter", "title:gt:a")]
    [TestCase("filter", "count:eq:abc")]
    [TestCase("filter", "severity:eq:Huge")]
    [TestCase("filter", "nope")]
    [TestCase("filter", "unknown:eq:1")]
    public void Invalid_input_is_a_validation_error(string kind, string value)
    {
        var request = kind == "sort" ? new ListRequest(Sort: value) : new ListRequest(Filters: [value]);
        Assert.ThrowsAsync<ValidationException>(() => Spec.ToPageAsync(Rows, request, CancellationToken.None));
    }
}

[TestFixture]
public sealed class ProjectAccessRequestTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    [Test]
    public void Defaults_to_learner_and_pending()
    {
        var r = ProjectAccessRequest.Create(1, Guid.NewGuid(), null, "please", Now);
        Assert.Multiple(() =>
        {
            Assert.That(r.RequestedRoleCode, Is.EqualTo(ProjectRoleCodes.Learner));
            Assert.That(r.Status, Is.EqualTo(AccessRequestStatus.Pending));
        });
    }

    [Test]
    public void Owner_or_manager_cannot_be_requested() =>
        Assert.Throws<DomainRuleException>(() => ProjectAccessRequest.Create(1, Guid.NewGuid(), ProjectRoleCodes.Owner, null, Now));

    [Test]
    public void Can_only_be_decided_once()
    {
        var r = ProjectAccessRequest.Create(1, Guid.NewGuid(), ProjectRoleCodes.Viewer, null, Now);
        r.Approve(Guid.NewGuid(), "ok", Now);
        Assert.Throws<DomainRuleException>(() => r.Reject(Guid.NewGuid(), null, Now));
    }

    [Test]
    public void Only_requester_can_cancel()
    {
        var user = Guid.NewGuid();
        var r = ProjectAccessRequest.Create(1, user, null, null, Now);
        Assert.Throws<DomainRuleException>(() => r.Cancel(Guid.NewGuid(), Now));
        r.Cancel(user, Now);
        Assert.That(r.Status, Is.EqualTo(AccessRequestStatus.Cancelled));
    }
}
