using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace KnowBase.API.Hubs;

[Authorize]
public sealed class KnowledgeHub(JobProgressAuthorization authorization) : Hub
{
    public async Task SubscribeProject(Guid projectId)
    {
        var user = Context.User;
        if (user is null
            || !await authorization.CanSubscribeToProjectAsync(
                user,
                projectId,
                Context.ConnectionAborted))
        {
            throw new HubException("Project access denied.");
        }

        await Groups.AddToGroupAsync(
            Context.ConnectionId,
            ProjectGroup(projectId),
            Context.ConnectionAborted);
    }

    public async Task SubscribeJob(Guid jobId)
    {
        var user = Context.User;
        var projectId = user is null
            ? null
            : await authorization.GetAuthorizedJobProjectAsync(
                user,
                jobId,
                Context.ConnectionAborted);
        if (projectId is null)
        {
            throw new HubException("Job access denied.");
        }

        await Groups.AddToGroupAsync(
            Context.ConnectionId,
            ProjectGroup(projectId.Value),
            Context.ConnectionAborted);
    }

    public static string ProjectGroup(Guid projectId)
    {
        return $"project:{projectId:N}";
    }
}
