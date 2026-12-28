using KnowledgeBase.Application.Abstractions.Messaging;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Behaviors;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Domain.Entities.Projects;
using Microsoft.EntityFrameworkCore;

namespace KnowledgeBase.Application.Features.Identity;

// Identity use cases delegate credential handling to IIdentityService (ASP.NET Core Identity).
// They skip the generic audit behavior: the identity adapter writes security audit events itself
// (without passwords or tokens).

public sealed record RegisterCommand(string Email, string DisplayName, string Password) : ICommand<RegisterResult>, ISkipAudit;

internal sealed class RegisterValidator : IValidator<RegisterCommand>
{
    public IEnumerable<(string Field, string Message)> Validate(RegisterCommand c)
    {
        if (string.IsNullOrWhiteSpace(c.Email) || !c.Email.Contains('@') || c.Email.Length > 256) yield return ("email", "A valid email is required.");
        if (string.IsNullOrWhiteSpace(c.DisplayName) || c.DisplayName.Trim().Length > 150) yield return ("displayName", "Display name is required (max 150).");
        if (string.IsNullOrEmpty(c.Password) || c.Password.Length < 8) yield return ("password", "Password must be at least 8 characters.");
    }
}

internal sealed class RegisterHandler(IIdentityService identity) : ICommandHandler<RegisterCommand, RegisterResult>
{
    public Task<RegisterResult> Handle(RegisterCommand c, CancellationToken ct) =>
        identity.RegisterAsync(c.Email.Trim(), c.DisplayName.Trim(), c.Password, ct);
}

public sealed record ConfirmEmailCommand(Guid UserId, string Token) : ICommand<Unit>, ISkipAudit;

internal sealed class ConfirmEmailHandler(IIdentityService identity) : ICommandHandler<ConfirmEmailCommand, Unit>
{
    public async Task<Unit> Handle(ConfirmEmailCommand c, CancellationToken ct)
    {
        await identity.ConfirmEmailAsync(c.UserId, c.Token, ct);
        return Unit.Value;
    }
}

public sealed record ResendConfirmationCommand(string Email) : ICommand<Unit>, ISkipAudit;

internal sealed class ResendConfirmationHandler(IIdentityService identity) : ICommandHandler<ResendConfirmationCommand, Unit>
{
    public async Task<Unit> Handle(ResendConfirmationCommand c, CancellationToken ct)
    {
        await identity.ResendConfirmationAsync(c.Email.Trim(), ct);
        return Unit.Value;
    }
}

public sealed record LoginCommand(string Email, string Password) : ICommand<AuthResult>, ISkipAudit;

internal sealed class LoginHandler(IIdentityService identity) : ICommandHandler<LoginCommand, AuthResult>
{
    public Task<AuthResult> Handle(LoginCommand c, CancellationToken ct) => identity.LoginAsync(c.Email.Trim(), c.Password, ct);
}

public sealed record RefreshSessionCommand(string RefreshToken) : ICommand<AuthResult>, ISkipAudit;

internal sealed class RefreshSessionHandler(IIdentityService identity) : ICommandHandler<RefreshSessionCommand, AuthResult>
{
    public Task<AuthResult> Handle(RefreshSessionCommand c, CancellationToken ct) => identity.RefreshAsync(c.RefreshToken, ct);
}

public sealed record LogoutCommand(string? RefreshToken) : ICommand<Unit>, ISkipAudit;

internal sealed class LogoutHandler(IIdentityService identity) : ICommandHandler<LogoutCommand, Unit>
{
    public async Task<Unit> Handle(LogoutCommand c, CancellationToken ct)
    {
        await identity.LogoutAsync(c.RefreshToken, ct);
        return Unit.Value;
    }
}

public sealed record ForgotPasswordCommand(string Email) : ICommand<Unit>, ISkipAudit;

internal sealed class ForgotPasswordHandler(IIdentityService identity) : ICommandHandler<ForgotPasswordCommand, Unit>
{
    public async Task<Unit> Handle(ForgotPasswordCommand c, CancellationToken ct)
    {
        // Never reveal whether the account exists.
        await identity.ForgotPasswordAsync(c.Email.Trim(), ct);
        return Unit.Value;
    }
}

public sealed record ResetPasswordCommand(string Email, string Token, string NewPassword) : ICommand<Unit>, ISkipAudit;

internal sealed class ResetPasswordHandler(IIdentityService identity) : ICommandHandler<ResetPasswordCommand, Unit>
{
    public async Task<Unit> Handle(ResetPasswordCommand c, CancellationToken ct)
    {
        await identity.ResetPasswordAsync(c.Email.Trim(), c.Token, c.NewPassword, ct);
        return Unit.Value;
    }
}

public sealed record ChangePasswordCommand(string CurrentPassword, string NewPassword, string? CurrentRefreshToken = null) : ICommand<Unit>;

internal sealed class ChangePasswordHandler(IIdentityService identity, ICurrentUser user) : ICommandHandler<ChangePasswordCommand, Unit>
{
    public async Task<Unit> Handle(ChangePasswordCommand c, CancellationToken ct)
    {
        await identity.ChangePasswordAsync(user.UserId, c.CurrentPassword, c.NewPassword, c.CurrentRefreshToken, ct);
        return Unit.Value;
    }
}

public sealed record ListMySessionsQuery(string? CurrentRefreshToken) : IQuery<IReadOnlyList<SessionDto>>;

internal sealed class ListMySessionsHandler(IIdentityService identity, ICurrentUser user) : IQueryHandler<ListMySessionsQuery, IReadOnlyList<SessionDto>>
{
    public Task<IReadOnlyList<SessionDto>> Handle(ListMySessionsQuery q, CancellationToken ct) =>
        identity.ListSessionsAsync(user.UserId, q.CurrentRefreshToken, ct);
}

public sealed record RevokeOtherSessionsCommand(string? CurrentRefreshToken) : ICommand<int>;

internal sealed class RevokeOtherSessionsHandler(IIdentityService identity, ICurrentUser user) : ICommandHandler<RevokeOtherSessionsCommand, int>
{
    public Task<int> Handle(RevokeOtherSessionsCommand c, CancellationToken ct) =>
        identity.RevokeOtherSessionsAsync(user.UserId, c.CurrentRefreshToken, ct);
}

public sealed record GetMyProfileQuery : IQuery<UserProfileDto>;

internal sealed class GetMyProfileHandler(IIdentityService identity, ICurrentUser user) : IQueryHandler<GetMyProfileQuery, UserProfileDto>
{
    public Task<UserProfileDto> Handle(GetMyProfileQuery q, CancellationToken ct) => identity.GetProfileAsync(user.UserId, ct);
}

public sealed record UpdateMyProfileCommand(string DisplayName) : ICommand<Unit>;

internal sealed class UpdateMyProfileHandler(IIdentityService identity, ICurrentUser user) : ICommandHandler<UpdateMyProfileCommand, Unit>
{
    public async Task<Unit> Handle(UpdateMyProfileCommand c, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(c.DisplayName) || c.DisplayName.Trim().Length > 150)
            throw ValidationException.For("displayName", "Display name is required (max 150).");
        await identity.UpdateProfileAsync(user.UserId, c.DisplayName.Trim(), ct);
        return Unit.Value;
    }
}

public sealed record PreferencesDto(string TimeZone, string Locale, string Theme);

public sealed record GetMyPreferencesQuery : IQuery<PreferencesDto>;

internal sealed class GetMyPreferencesHandler(IApplicationDbContext db, ICurrentUser user) : IQueryHandler<GetMyPreferencesQuery, PreferencesDto>
{
    public async Task<PreferencesDto> Handle(GetMyPreferencesQuery q, CancellationToken ct)
    {
        var p = await db.UserPreferences.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == user.UserId, ct);
        return p is null ? new PreferencesDto("UTC", "en-US", "system") : new PreferencesDto(p.TimeZone, p.Locale, p.Theme);
    }
}

public sealed record UpdateMyPreferencesCommand(string TimeZone, string Locale, string Theme) : ICommand<Unit>;

internal sealed class UpdateMyPreferencesHandler(IApplicationDbContext db, ICurrentUser user, IClock clock)
    : ICommandHandler<UpdateMyPreferencesCommand, Unit>
{
    public async Task<Unit> Handle(UpdateMyPreferencesCommand c, CancellationToken ct)
    {
        var p = await db.UserPreferences.FirstOrDefaultAsync(x => x.UserId == user.UserId, ct);
        if (p is null)
        {
            p = UserPreference.Default(user.UserId, clock.UtcNow);
            db.UserPreferences.Add(p);
        }
        p.Update(c.TimeZone, c.Locale, c.Theme, clock.UtcNow);
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed record SearchUsersQuery(string? Term) : IQuery<IReadOnlyList<UserSummary>>;

internal sealed class SearchUsersHandler(IUserDirectory users) : IQueryHandler<SearchUsersQuery, IReadOnlyList<UserSummary>>
{
    public async Task<IReadOnlyList<UserSummary>> Handle(SearchUsersQuery q, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q.Term) || q.Term.Trim().Length < 2) return [];
        var list = await users.SearchAsync(q.Term.Trim(), 10, ct);
        return list.Where(u => u.IsActive).ToList();
    }
}
