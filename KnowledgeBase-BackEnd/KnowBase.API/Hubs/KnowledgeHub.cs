using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Security;
using KnowledgeBase.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace KnowBase.API.Hubs;

/// <summary>
/// Authenticated real-time channel for job progress and project events. Subscriptions are authorized against
/// SQL membership on every join; clients re-join (and are re-authorized) after reconnecting. Polling remains the fallback.
/// </summary>
[Authorize]
public sealed class KnowledgeHub(IProjectAccess access) : Hub
{
    public const string Path = "/hubs/knowledge";
    public const string OperatorsGroup = "operators";

    public static string ProjectGroup(long projectId) => $"project:{projectId}";

    public override async Task OnConnectedAsync()
    {
        if (Context.User?.Claims.Any(c => c.Type == SystemPermissions.ClaimType && c.Value == SystemPermissions.JobsOperate) == true)
            await Groups.AddToGroupAsync(Context.ConnectionId, OperatorsGroup);
        await base.OnConnectedAsync();
    }

    public async Task<bool> JoinProject(long projectId)
    {
        if (!Guid.TryParse(Context.User?.FindFirst("sub")?.Value, out var userId)) return false;
        var info = await access.TryGetAsync(projectId, userId, Context.ConnectionAborted);
        if (info is null || !info.Has(ProjectPermission.View)) return false;
        await Groups.AddToGroupAsync(Context.ConnectionId, ProjectGroup(projectId));
        return true;
    }

    public Task LeaveProject(long projectId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, ProjectGroup(projectId));
}

public sealed class HubRealtimeNotifier(IHubContext<KnowledgeHub> hub, ILogger<HubRealtimeNotifier> logger) : IRealtimeNotifier
{
    public async Task JobUpdatedAsync(JobUpdate update, CancellationToken ct = default)
    {
        try
        {
            await hub.Clients.Groups(KnowledgeHub.ProjectGroup(update.ProjectId), KnowledgeHub.OperatorsGroup).SendAsync("jobUpdated", update, ct);
        }
        catch (Exception ex) { logger.LogDebug(ex, "SignalR job notification failed"); }
    }

    public async Task ProjectEventAsync(long projectId, string eventType, object payload, CancellationToken ct = default)
    {
        try
        {
            await hub.Clients.Group(KnowledgeHub.ProjectGroup(projectId)).SendAsync("projectEvent", new { projectId, type = eventType, payload }, ct);
        }
        catch (Exception ex) { logger.LogDebug(ex, "SignalR project notification failed"); }
    }
}
