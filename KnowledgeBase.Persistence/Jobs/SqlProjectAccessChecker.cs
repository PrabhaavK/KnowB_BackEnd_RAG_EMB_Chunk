using System.Security.Claims;
using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Domain.Constants;
using KnowledgeBase.Persistence.DbContexts;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Persistence.Jobs;

public sealed class SqlProjectAccessChecker(ApplicationDbContext dbContext)
    : IProjectAccessChecker
{
    public async Task<bool> CanAccessProjectAsync(
        ClaimsPrincipal principal,
        Guid projectId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);

        if (principal.IsInRole(RoleNames.Admin))
        {
            return true;
        }

        var userIdValue = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdValue, out var userId))
        {
            return false;
        }

        return await dbContext.Projects.AnyAsync(
            project => project.Id == projectId
                && (project.CreatedByUserId == userId
                    || project.Members.Any(member => member.UserId == userId)),
            ct);
    }
}
