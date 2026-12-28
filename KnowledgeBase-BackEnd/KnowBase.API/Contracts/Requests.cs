using System.ComponentModel.DataAnnotations;
using KnowledgeBase.Application.Features.Assessments;

namespace KnowBase.API.Contracts;

// Transport-specific request models: explicit fields only (no over-posting, no internal entities).
// Data annotations give early 400s and document limits in OpenAPI; the Application validators remain authoritative.

// ───────────── Account ─────────────

/// <summary>New account.</summary>
/// <param name="Email">Work email; becomes the sign-in name.</param>
/// <param name="DisplayName">Name shown to other users.</param>
/// <param name="Password">At least 10 characters with upper case, lower case, a digit and a symbol.</param>
public sealed record RegisterRequest([Required, EmailAddress, MaxLength(256)] string Email, [Required, MaxLength(100)] string DisplayName,
    [Required, MinLength(10), MaxLength(128)] string Password);

/// <summary>Email confirmation from the verification link.</summary>
/// <param name="UserId">User id from the link.</param>
/// <param name="Token">Token from the link.</param>
public sealed record ConfirmEmailRequest(Guid UserId, [Required] string Token);

/// <summary>An email address.</summary>
/// <param name="Email">Account email.</param>
public sealed record EmailRequest([Required, EmailAddress, MaxLength(256)] string Email);

/// <summary>Sign-in credentials.</summary>
/// <param name="Email">Account email.</param>
/// <param name="Password">Password.</param>
public sealed record LoginRequest([Required, EmailAddress, MaxLength(256)] string Email, [Required, MaxLength(128)] string Password);

/// <summary>Password reset from the emailed link.</summary>
/// <param name="Email">Account email.</param>
/// <param name="Token">Token from the link.</param>
/// <param name="NewPassword">New password (same policy as registration).</param>
public sealed record ResetPasswordRequest([Required, EmailAddress] string Email, [Required] string Token, [Required, MinLength(10), MaxLength(128)] string NewPassword);

/// <summary>Password change for the signed-in user.</summary>
/// <param name="CurrentPassword">Current password.</param>
/// <param name="NewPassword">New password (same policy as registration).</param>
public sealed record ChangePasswordRequest([Required] string CurrentPassword, [Required, MinLength(10), MaxLength(128)] string NewPassword);

/// <summary>Profile update.</summary>
/// <param name="DisplayName">Name shown to other users.</param>
public sealed record UpdateProfileRequest([Required, MaxLength(100)] string DisplayName);

/// <summary>Display preferences.</summary>
/// <param name="TimeZone">IANA time zone, e.g. <c>Asia/Kolkata</c>.</param>
/// <param name="Locale">Locale, e.g. <c>en-IN</c>.</param>
/// <param name="Theme"><c>light</c>, <c>dark</c> or <c>system</c>.</param>
public sealed record UpdatePreferencesRequest([Required, MaxLength(80)] string TimeZone, [Required, MaxLength(16)] string Locale, [Required, MaxLength(16)] string Theme);

// ───────────── Projects and access ─────────────

/// <summary>New project.</summary>
/// <param name="Code">Unique short code (letters, digits, '-' and '_'), e.g. <c>PAY-PLATFORM</c>.</param>
/// <param name="Name">Display name.</param>
/// <param name="Description">What the project is about.</param>
public sealed record CreateProjectRequest([Required, MaxLength(40)] string Code, [Required, MaxLength(200)] string Name, [MaxLength(2000)] string? Description);

/// <summary>Project details.</summary>
/// <param name="Name">Display name.</param>
/// <param name="Description">What the project is about.</param>
public sealed record UpdateProjectRequest([Required, MaxLength(200)] string Name, [MaxLength(2000)] string? Description);

/// <summary>New member.</summary>
/// <param name="Email">Email of an existing, active account.</param>
/// <param name="RoleCode"><c>Owner</c>, <c>Manager</c>, <c>Contributor</c>, <c>Learner</c> or <c>Viewer</c>.</param>
public sealed record AddMemberRequest([Required, EmailAddress] string Email, [Required, MaxLength(32)] string RoleCode);

/// <summary>Member role change.</summary>
/// <param name="RoleCode"><c>Owner</c>, <c>Manager</c>, <c>Contributor</c>, <c>Learner</c> or <c>Viewer</c>.</param>
public sealed record ChangeRoleRequest([Required, MaxLength(32)] string RoleCode);

/// <summary>Access request.</summary>
/// <param name="RequestedRole"><c>Viewer</c>, <c>Learner</c> (default) or <c>Contributor</c>.</param>
/// <param name="Message">Why access is needed (shown to approvers).</param>
public sealed record CreateAccessRequestRequest([MaxLength(32)] string? RequestedRole, [MaxLength(1000)] string? Message);

/// <summary>Decision on an access request.</summary>
/// <param name="Approve">true to approve, false to reject.</param>
/// <param name="Role">Role to grant (defaults to the requested role).</param>
/// <param name="Note">Optional note sent to the requester.</param>
public sealed record DecideAccessRequestRequest(bool Approve, [MaxLength(32)] string? Role, [MaxLength(1000)] string? Note);

// ───────────── Documents and chat ─────────────

/// <summary>Document metadata.</summary>
/// <param name="Title">Title.</param>
/// <param name="Category">Category, e.g. General, Runbook, SourceCode.</param>
/// <param name="Description">Description.</param>
public sealed record UpdateDocumentRequest([Required, MaxLength(250)] string Title, [MaxLength(60)] string? Category, [MaxLength(1000)] string? Description);

/// <summary>New conversation.</summary>
/// <param name="Title">Optional title (otherwise taken from the first question).</param>
public sealed record StartConversationRequest([MaxLength(200)] string? Title);

/// <summary>Conversation change.</summary>
/// <param name="Title">New title.</param>
/// <param name="Archive">true to archive, false to restore.</param>
public sealed record UpdateConversationRequest([MaxLength(200)] string? Title, bool? Archive);

/// <summary>A question for the project assistant.</summary>
/// <param name="ConversationId">Existing conversation; omit to start a new one.</param>
/// <param name="Question">The question (max 4,000 characters).</param>
public sealed record AskRequest(long? ConversationId, [Required, MaxLength(4000)] string Question);

// ───────────── Knowledge transfer and artifacts ─────────────

/// <summary>KT session.</summary>
/// <param name="Title">Title.</param>
/// <param name="Agenda">Agenda (Markdown).</param>
/// <param name="StartUtc">Start (UTC).</param>
/// <param name="EndUtc">End (UTC); must be after the start.</param>
/// <param name="HostUserId">Host (defaults to the caller).</param>
/// <param name="ParticipantIds">Invited project members.</param>
/// <param name="Schedule">true to schedule now, false to keep as draft.</param>
public sealed record SaveKtSessionRequest([Required, MaxLength(200)] string Title, string? Agenda, DateTime StartUtc, DateTime EndUtc, Guid? HostUserId,
    IReadOnlyList<Guid>? ParticipantIds, bool Schedule);

/// <summary>A named action, e.g. <c>publish</c>, <c>complete</c>, <c>cancel</c>.</summary>
/// <param name="Action">Action name (see the endpoint description).</param>
public sealed record ActionRequest([Required, MaxLength(32)] string Action);

/// <summary>Attendance of one participant.</summary>
/// <param name="UserId">Participant.</param>
/// <param name="Status"><c>Invited</c>, <c>Attended</c>, <c>Absent</c> or <c>Declined</c>.</param>
public sealed record AttendanceRequest(Guid UserId, [Required] string Status);

/// <summary>Transcript text.</summary>
/// <param name="Text">Plain text, 20 – 2,000,000 characters.</param>
public sealed record TranscriptRequest([Required, MinLength(20)] string Text);

/// <summary>Review decision.</summary>
/// <param name="Approve">true to approve, false to reject.</param>
/// <param name="Comment">Reviewer comment.</param>
public sealed record ReviewRequest(bool Approve, [MaxLength(2000)] string? Comment);

/// <summary>New AI artifact.</summary>
/// <param name="Title">Title.</param>
/// <param name="Kind"><c>Guide</c>, <c>Summary</c> or <c>TechnicalDoc</c>.</param>
/// <param name="SourceDocumentIds">Source documents (1 – 20).</param>
/// <param name="Instructions">Extra instructions for the AI.</param>
public sealed record GenerateArtifactRequest([Required, MaxLength(200)] string Title, [Required] string Kind, [Required, MinLength(1)] IReadOnlyList<long> SourceDocumentIds,
    [MaxLength(4000)] string? Instructions);

/// <summary>Regeneration instructions.</summary>
/// <param name="Instructions">What to change.</param>
public sealed record RegenerateRequest([MaxLength(4000)] string? Instructions);

// ───────────── Learning ─────────────

/// <summary>New onboarding plan.</summary>
/// <param name="AssignedUserId">Member who follows the plan (defaults to the caller).</param>
/// <param name="Title">Title.</param>
/// <param name="Focus">Focus areas for the AI.</param>
/// <param name="DueUtc">Due date (UTC).</param>
/// <param name="SourceDocumentIds">Documents to base the plan on (defaults to all).</param>
public sealed record GeneratePlanRequest(Guid? AssignedUserId, [Required, MaxLength(200)] string Title, [MaxLength(2000)] string? Focus, DateTime? DueUtc,
    IReadOnlyList<long>? SourceDocumentIds);

/// <summary>Task completion.</summary>
/// <param name="Completed">true when done.</param>
public sealed record TaskCompletionRequest(bool Completed);

/// <summary>Manual plan task.</summary>
/// <param name="Title">Title.</param>
/// <param name="Instructions">What to do.</param>
/// <param name="SourceVersionId">Optional linked document version.</param>
public sealed record AddTaskRequest([Required, MaxLength(200)] string Title, [Required, MaxLength(4000)] string Instructions, long? SourceVersionId);

/// <summary>New assessment.</summary>
/// <param name="Title">Title.</param>
/// <param name="PassPercent">Pass mark 0 – 100.</param>
public sealed record CreateAssessmentRequest([Required, MaxLength(200)] string Title, [Range(0, 100)] decimal PassPercent);

/// <summary>AI assessment generation.</summary>
/// <param name="Title">Title.</param>
/// <param name="Topic">Topic focus.</param>
/// <param name="SourceDocumentIds">Documents to use (defaults to all).</param>
/// <param name="QuestionCount">Number of questions (1 – 25).</param>
/// <param name="PassPercent">Pass mark 0 – 100.</param>
public sealed record GenerateAssessmentRequest([Required, MaxLength(200)] string Title, [MaxLength(500)] string? Topic, IReadOnlyList<long>? SourceDocumentIds,
    [Range(1, 25)] int QuestionCount, [Range(0, 100)] decimal PassPercent);

/// <summary>Assessment details.</summary>
/// <param name="Title">Title.</param>
/// <param name="PassPercent">Pass mark 0 – 100.</param>
public sealed record UpdateAssessmentRequest([Required, MaxLength(200)] string Title, [Range(0, 100)] decimal PassPercent);

/// <summary>Attempt answers.</summary>
/// <param name="Answers">One option per question; unanswered questions score zero.</param>
public sealed record SubmitAttemptRequest([Required] IReadOnlyList<AnswerInput> Answers);

/// <summary>New knowledge gap.</summary>
/// <param name="Topic">Missing topic.</param>
/// <param name="Description">What is missing and why it matters.</param>
/// <param name="Severity"><c>Low</c>, <c>Medium</c> or <c>High</c>.</param>
public sealed record CreateGapRequest([Required, MaxLength(200)] string Topic, [Required, MaxLength(2000)] string Description, [Required] string Severity);

/// <summary>Gap analysis input.</summary>
/// <param name="Topics">Expected topics; omit to let the AI derive them.</param>
public sealed record AnalyzeGapsRequest(IReadOnlyList<string>? Topics);

/// <summary>Gap action.</summary>
/// <param name="Action"><c>assign</c>, <c>severity</c>, <c>resolve</c>, <c>dismiss</c> or <c>reopen</c>.</param>
/// <param name="AssignedUserId">Owner for <c>assign</c>.</param>
/// <param name="Severity">New severity for <c>severity</c>.</param>
/// <param name="Note">Resolution or dismissal note.</param>
public sealed record GapActionRequest([Required] string Action, Guid? AssignedUserId, string? Severity, [MaxLength(2000)] string? Note);

// ───────────── Administration ─────────────

/// <summary>Account activation.</summary>
/// <param name="Active">true to activate, false to deactivate.</param>
public sealed record SetActiveRequest(bool Active);

/// <summary>Global roles.</summary>
/// <param name="Roles">Any of <c>Admin</c>, <c>Auditor</c>, <c>Operator</c>, <c>User</c>.</param>
public sealed record SetRolesRequest([Required] IReadOnlyList<string> Roles);

/// <summary>Role permissions.</summary>
/// <param name="Permissions">Any of <c>users.manage</c>, <c>roles.manage</c>, <c>audit.read</c>, <c>jobs.operate</c>, <c>projects.create</c>.</param>
public sealed record SetPermissionsRequest([Required] IReadOnlyList<string> Permissions);

// ───────────── Responses ─────────────

/// <summary>Id of the created or affected resource.</summary>
/// <param name="Id">Resource id.</param>
public sealed record IdResponse(long Id);

/// <summary>Id of a queued background job (null when nothing was queued).</summary>
/// <param name="JobId">Job id.</param>
public sealed record JobIdResponse(long? JobId);

/// <summary>Onboarding plan progress.</summary>
/// <param name="ProgressPercent">0 – 100.</param>
public sealed record ProgressResponse(int ProgressPercent);
