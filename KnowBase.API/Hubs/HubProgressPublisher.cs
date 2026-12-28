using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Application.Jobs;
using Microsoft.AspNetCore.SignalR;

namespace KnowBase.API.Hubs;

public sealed class HubProgressPublisher(IHubContext<KnowledgeHub> hubContext)
    : IJobProgressPublisher
{
    public Task PublishAsync(JobProgressUpdate progress, CancellationToken ct)
    {
        return hubContext.Clients
            .Group(KnowledgeHub.ProjectGroup(progress.ProjectId))
            .SendAsync("JobProgress", progress, ct);
    }
}
