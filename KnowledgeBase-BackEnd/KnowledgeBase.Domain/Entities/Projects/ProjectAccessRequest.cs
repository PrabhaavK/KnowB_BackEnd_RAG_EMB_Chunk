using KnowledgeBase.Domain.Common;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Domain.Exceptions;

namespace KnowledgeBase.Domain.Entities.Projects;

/// <summary>
/// A user's request to join a project (core.ProjectAccessRequests). At most one Pending request exists per
/// (project, user). Approval is performed by a project manager/owner or a platform administrator and results
/// in an active membership with the approved role.
/// </summary>
public sealed class ProjectAccessRequest : Entity<long>, IProjectOwned, IHasRowVersion
{
    private ProjectAccessRequest() { }

    public long ProjectId { get; private set; }
    public Guid UserId { get; private set; }
    public string RequestedRoleCode { get; private set; } = ProjectRoleCodes.Learner;
    public string? Message { get; private set; }
    public AccessRequestStatus Status { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? DecidedUtc { get; private set; }
    public Guid? DecidedByUserId { get; private set; }
    public string? DecisionNote { get; private set; }
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();

    public static ProjectAccessRequest Create(long projectId, Guid userId, string? requestedRoleCode, string? message, DateTime nowUtc)
    {
        var role = string.IsNullOrWhiteSpace(requestedRoleCode) ? ProjectRoleCodes.Learner : requestedRoleCode.Trim();
        Guard.That(role is ProjectRoleCodes.Learner or ProjectRoleCodes.Viewer or ProjectRoleCodes.Contributor,
            "Access can be requested as Viewer, Learner or Contributor.");
        return new ProjectAccessRequest
        {
            ProjectId = projectId,
            UserId = userId,
            RequestedRoleCode = role,
            Message = Guard.Optional(message, "Message", 1000),
            Status = AccessRequestStatus.Pending,
            CreatedUtc = nowUtc
        };
    }

    public void Approve(Guid deciderId, string? note, DateTime nowUtc) => Decide(AccessRequestStatus.Approved, deciderId, note, nowUtc);

    public void Reject(Guid deciderId, string? note, DateTime nowUtc) => Decide(AccessRequestStatus.Rejected, deciderId, note, nowUtc);

    public void Cancel(Guid userId, DateTime nowUtc)
    {
        if (userId != UserId) throw new DomainRuleException("Only the requester can cancel this request.");
        Decide(AccessRequestStatus.Cancelled, userId, null, nowUtc);
    }

    private void Decide(AccessRequestStatus status, Guid deciderId, string? note, DateTime nowUtc)
    {
        if (Status != AccessRequestStatus.Pending) throw new DomainRuleException("This request has already been decided.");
        Status = status;
        DecidedByUserId = deciderId;
        DecidedUtc = nowUtc;
        DecisionNote = Guard.Optional(note, "Note", 1000);
    }
}
