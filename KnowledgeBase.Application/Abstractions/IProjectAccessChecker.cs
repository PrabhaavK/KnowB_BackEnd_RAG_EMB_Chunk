using System.Security.Claims;

namespace KnowledgeBase.Application.Abstractions;

public interface IProjectAccessChecker
{
    Task<bool> CanAccessProjectAsync(
        ClaimsPrincipal principal,
        Guid projectId,
        CancellationToken ct);
}
