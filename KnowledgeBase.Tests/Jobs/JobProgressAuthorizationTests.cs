using System.Security.Claims;
using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Application.Jobs;
using KnowledgeBase.Domain.Entities;
using KnowledgeBase.Domain.Enums;
using KnowBase.API.Hubs;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;

namespace KnowledgeBase.Tests.Jobs;

public sealed class JobProgressAuthorizationTests
{
    [Fact]
    public async Task GetAuthorizedJobProject_WhenUserLacksProjectAccess_ReturnsNull()
    {
        var projectId = Guid.NewGuid();
        var jobStore = new StubJobStore(projectId);
        var authorization = new JobProgressAuthorization(
            jobStore,
            new StubProjectAccessChecker(canAccess: false));

        var result = await authorization.GetAuthorizedJobProjectAsync(
            CreatePrincipal(),
            Guid.NewGuid(),
            CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task GetAuthorizedJobProject_WhenUserIsProjectMember_ReturnsProjectId()
    {
        var projectId = Guid.NewGuid();
        var authorization = new JobProgressAuthorization(
            new StubJobStore(projectId),
            new StubProjectAccessChecker(canAccess: true));

        var result = await authorization.GetAuthorizedJobProjectAsync(
            CreatePrincipal(),
            Guid.NewGuid(),
            CancellationToken.None);

        Assert.Equal(projectId, result);
    }

    [Fact]
    public void KnowledgeHub_RequiresAuthentication()
    {
        Assert.Contains(
            typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute),
            typeof(KnowledgeHub).GetCustomAttributes(inherit: true).Select(attribute => attribute.GetType()));
    }

    [Fact]
    public async Task SubscribeProject_WhenUserIsUnauthorized_DoesNotJoinProgressGroup()
    {
        var groups = new CapturingGroupManager();
        var hub = new KnowledgeHub(new JobProgressAuthorization(
            new StubJobStore(null),
            new StubProjectAccessChecker(canAccess: false)))
        {
            Context = new TestHubCallerContext(CreatePrincipal()),
            Groups = groups
        };

        await Assert.ThrowsAsync<HubException>(
            () => hub.SubscribeProject(Guid.NewGuid()));

        Assert.Empty(groups.JoinedGroups);
    }

    [Fact]
    public async Task SubscribeProject_WhenUserIsAuthorized_JoinsProjectProgressGroup()
    {
        var projectId = Guid.NewGuid();
        var groups = new CapturingGroupManager();
        var hub = new KnowledgeHub(new JobProgressAuthorization(
            new StubJobStore(projectId),
            new StubProjectAccessChecker(canAccess: true)))
        {
            Context = new TestHubCallerContext(CreatePrincipal()),
            Groups = groups
        };

        await hub.SubscribeProject(projectId);

        Assert.Equal(
            new[] { KnowledgeHub.ProjectGroup(projectId) },
            groups.JoinedGroups);
    }

    private static ClaimsPrincipal CreatePrincipal()
    {
        return new ClaimsPrincipal(
            new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "17")],
                authenticationType: "test"));
    }

    private sealed class StubProjectAccessChecker(bool canAccess) : IProjectAccessChecker
    {
        public Task<bool> CanAccessProjectAsync(
            ClaimsPrincipal principal,
            Guid projectId,
            CancellationToken ct)
        {
            return Task.FromResult(canAccess);
        }
    }

    private sealed class StubJobStore(Guid? projectId) : IJobStore
    {
        public Task EnqueueAsync(BackgroundJob job, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<JobLease?> ClaimNextAsync(
            DateTimeOffset now,
            TimeSpan leaseDuration,
            int maxAttempts,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> RenewLeaseAsync(
            JobLease lease,
            DateTimeOffset now,
            TimeSpan leaseDuration,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> CompleteAsync(
            JobLease lease,
            DateTimeOffset now,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> FailAsync(
            JobLease lease,
            DateTimeOffset now,
            string safeError,
            bool isTransient,
            int maxAttempts,
            TimeSpan retryDelay,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> ReportProgressAsync(
            JobLease lease,
            DateTimeOffset now,
            int progressPercent,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> RetryAsync(Guid jobId, DateTimeOffset now, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<bool> CancelAsync(Guid jobId, DateTimeOffset now, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<BackgroundJob>> ListAsync(
            BackgroundJobStatus? status,
            Guid? projectId,
            int skip,
            int take,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<BackgroundJob?> GetAsync(Guid jobId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<Guid?> GetProjectIdAsync(Guid jobId, CancellationToken ct) =>
            Task.FromResult(projectId);
    }

    private sealed class CapturingGroupManager : IGroupManager
    {
        public List<string> JoinedGroups { get; } = [];

        public Task AddToGroupAsync(
            string connectionId,
            string groupName,
            CancellationToken cancellationToken = default)
        {
            JoinedGroups.Add(groupName);
            return Task.CompletedTask;
        }

        public Task RemoveFromGroupAsync(
            string connectionId,
            string groupName,
            CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class TestHubCallerContext(ClaimsPrincipal user) : HubCallerContext
    {
        private readonly IDictionary<object, object?> _items = new Dictionary<object, object?>();

        public override string ConnectionId => "connection-1";
        public override string? UserIdentifier => user.FindFirstValue(ClaimTypes.NameIdentifier);
        public override ClaimsPrincipal User => user;
        public override IDictionary<object, object?> Items => _items;

        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort()
        {
        }
    }
}
