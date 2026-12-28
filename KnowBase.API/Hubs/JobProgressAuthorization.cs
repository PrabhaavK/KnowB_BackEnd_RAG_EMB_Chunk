using System.Security.Claims;
using KnowledgeBase.Application.Abstractions;

namespace KnowBase.API.Hubs;

public sealed class JobProgressAuthorization(
    IJobStore jobStore,
    IProjectAccessChecker projectAccessChecker)
{
    public Task<bool> CanSubscribeToProjectAsync(
        ClaimsPrincipal principal,
        Guid projectId,
        CancellationToken ct)
    {
        return projectAccessChecker.CanAccessProjectAsync(principal, projectId, ct);
    }

    public async Task<Guid?> GetAuthorizedJobProjectAsync(
        ClaimsPrincipal principal,
        Guid jobId,
        CancellationToken ct)
    {
        var projectId = await jobStore.GetProjectIdAsync(jobId, ct);
        if (projectId is null
            || !await projectAccessChecker.CanAccessProjectAsync(principal, projectId.Value, ct))
        {
            return null;
        }

        return projectId;
    }
}
