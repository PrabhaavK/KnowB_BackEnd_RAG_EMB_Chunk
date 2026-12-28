using KnowBase.API.Contracts;
using KnowBase.API.Security;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Application.Features.Identity;
using KnowledgeBase.Application.Features.Projects;
using KnowledgeBase.Application.Features.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace KnowBase.API.Controllers;

/// <summary>Access token returned after sign-in or refresh. The refresh token is set as an HttpOnly cookie.</summary>
/// <param name="AccessToken">JWT to send as <c>Authorization: Bearer &lt;token&gt;</c>.</param>
/// <param name="ExpiresUtc">When the access token expires (UTC).</param>
/// <param name="User">The signed-in user's profile, global roles and permissions.</param>
public sealed record SessionResponse(string AccessToken, DateTime ExpiresUtc, UserProfileDto User);

/// <summary>OAuth 2.0 token response (used by the Swagger "Authorize" password flow).</summary>
public sealed record OAuthTokenResponse(
    [property: System.Text.Json.Serialization.JsonPropertyName("access_token")] string AccessToken,
    [property: System.Text.Json.Serialization.JsonPropertyName("token_type")] string TokenType,
    [property: System.Text.Json.Serialization.JsonPropertyName("expires_in")] int ExpiresIn);

/// <summary>
/// Account lifecycle: registration, email confirmation, sign-in, session refresh, sign-out and password reset.
/// All endpoints are anonymous and rate limited per client IP.
/// </summary>
[AllowAnonymous]
[EnableRateLimiting(Policies.AuthRateLimit)]
[Tags("Authentication")]
public sealed class AuthController : ApiControllerBase
{
    /// <summary>Registers a new account.</summary>
    /// <remarks>
    /// Depending on configuration the account must confirm its email address and/or be approved by an
    /// administrator before it can sign in. The response says which steps are pending.
    /// Password policy: at least 10 characters with upper case, lower case, a digit and a symbol.
    /// </remarks>
    /// <response code="200">Account created.</response>
    /// <response code="400">Invalid email/password or the email is already registered.</response>
    [HttpPost("auth/register")]
    [ProducesResponseType<RegisterResult>(StatusCodes.Status200OK)]
    public async Task<ActionResult<RegisterResult>> Register(RegisterRequest r) => Ok(await Send(new RegisterCommand(r.Email, r.DisplayName, r.Password)));

    /// <summary>Confirms an email address with the token from the verification email.</summary>
    /// <response code="204">Email confirmed.</response>
    /// <response code="400">The link is invalid or expired.</response>
    [HttpPost("auth/confirm-email")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ConfirmEmail(ConfirmEmailRequest r)
    {
        await Send(new ConfirmEmailCommand(r.UserId, r.Token));
        return NoContent();
    }

    /// <summary>Sends a new verification email when the account exists and is not yet confirmed.</summary>
    /// <response code="202">Accepted. The response is identical whether or not the account exists.</response>
    [HttpPost("auth/resend-confirmation")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Resend(EmailRequest r)
    {
        await Send(new ResendConfirmationCommand(r.Email));
        return Accepted();
    }

    /// <summary>Signs in with email and password.</summary>
    /// <remarks>
    /// Returns a short-lived JWT access token and sets the <c>kh_refresh</c> HttpOnly cookie (path <c>/api/v1/auth</c>)
    /// used by <c>POST /auth/refresh</c>. Five failed attempts lock the account for 15 minutes.
    /// Error codes: <c>invalid_credentials</c>, <c>locked_out</c>, <c>email_not_confirmed</c>, <c>account_pending_approval</c>.
    /// </remarks>
    /// <response code="200">Signed in.</response>
    /// <response code="401">Sign-in refused; see <c>code</c>.</response>
    [HttpPost("auth/login")]
    [ProducesResponseType<SessionResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<SessionResponse>> Login(LoginRequest r)
    {
        var result = await Send(new LoginCommand(r.Email, r.Password));
        RefreshCookie.Set(Response, result.RefreshToken, result.RefreshTokenExpiresUtc);
        return Ok(new SessionResponse(result.AccessToken, result.AccessTokenExpiresUtc, result.User));
    }

    /// <summary>OAuth 2.0 password grant for Swagger UI and API tools.</summary>
    /// <remarks>
    /// Form fields: <c>grant_type=password</c>, <c>username</c> (email) and <c>password</c>. Applies the same checks as
    /// <c>/auth/login</c>. In Swagger click <b>Authorize</b> → <b>oauth2 (password)</b>, enter email and password.
    /// </remarks>
    /// <response code="200">Token issued.</response>
    /// <response code="400">Unsupported grant type or missing fields.</response>
    /// <response code="401">Invalid credentials or the account cannot sign in.</response>
    [HttpPost("auth/token")]
    [Consumes("application/x-www-form-urlencoded")]
    [ProducesResponseType<OAuthTokenResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<OAuthTokenResponse>> Token([FromForm(Name = "grant_type")] string grantType,
        [FromForm(Name = "username")] string username, [FromForm(Name = "password")] string password)
    {
        if (!string.Equals(grantType, "password", StringComparison.Ordinal))
            throw ValidationException.For("grant_type", "Only grant_type=password is supported.");
        var result = await Send(new LoginCommand(username, password));
        RefreshCookie.Set(Response, result.RefreshToken, result.RefreshTokenExpiresUtc);
        var expiresIn = (int)Math.Max(0, (result.AccessTokenExpiresUtc - DateTime.UtcNow).TotalSeconds);
        return Ok(new OAuthTokenResponse(result.AccessToken, "Bearer", expiresIn));
    }

    /// <summary>Issues a new access token from the refresh cookie.</summary>
    /// <remarks>The refresh token is rotated on every call; reusing an old one signs out the whole session family.</remarks>
    /// <response code="200">Session restored.</response>
    /// <response code="401"><c>session_expired</c> — sign in again.</response>
    [HttpPost("auth/refresh")]
    [ProducesResponseType<SessionResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<SessionResponse>> Refresh()
    {
        var token = Request.Cookies[RefreshCookie.Name];
        try
        {
            var result = await Send(new RefreshSessionCommand(token ?? string.Empty));
            RefreshCookie.Set(Response, result.RefreshToken, result.RefreshTokenExpiresUtc);
            return Ok(new SessionResponse(result.AccessToken, result.AccessTokenExpiresUtc, result.User));
        }
        catch
        {
            RefreshCookie.Clear(Response);
            throw;
        }
    }

    /// <summary>Signs out this browser (revokes the refresh-token family and clears the cookie).</summary>
    /// <response code="204">Signed out.</response>
    [HttpPost("auth/logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout()
    {
        await Send(new LogoutCommand(Request.Cookies[RefreshCookie.Name]));
        RefreshCookie.Clear(Response);
        return NoContent();
    }

    /// <summary>Sends a password reset link.</summary>
    /// <response code="202">Accepted. The response is identical whether or not the account exists.</response>
    [HttpPost("auth/forgot-password")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ForgotPassword(EmailRequest r)
    {
        await Send(new ForgotPasswordCommand(r.Email));
        return Accepted();
    }

    /// <summary>Sets a new password with the token from the reset email. Signs out all sessions.</summary>
    /// <response code="204">Password changed.</response>
    /// <response code="400">Invalid/expired token or the password does not meet the policy.</response>
    [HttpPost("auth/reset-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest r)
    {
        await Send(new ResetPasswordCommand(r.Email, r.Token, r.NewPassword));
        return NoContent();
    }
}

/// <summary>
/// Signed-in sessions of the current user. These routes live under <c>/auth</c> so the browser sends the
/// refresh cookie, which identifies the current session.
/// </summary>
[Tags("Account")]
public sealed class SessionsController : ApiControllerBase
{
    /// <summary>Changes the current user's password.</summary>
    /// <remarks>Rotates the security stamp and signs out every other device; this browser stays signed in.</remarks>
    /// <response code="204">Password changed.</response>
    /// <response code="400"><c>currentPassword</c> is wrong or the new password does not meet the policy.</response>
    [HttpPost("auth/change-password")]
    [HttpPost("me/change-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest r)
    {
        await Send(new ChangePasswordCommand(r.CurrentPassword, r.NewPassword, Request.Cookies[RefreshCookie.Name]));
        return NoContent();
    }

    /// <summary>Lists the current user's active sessions (devices/browsers).</summary>
    [HttpGet("auth/sessions")]
    [ProducesResponseType<IReadOnlyList<SessionDto>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<SessionDto>> List() => Send(new ListMySessionsQuery(Request.Cookies[RefreshCookie.Name]));

    /// <summary>Signs out every other session of the current user.</summary>
    /// <response code="200">Number of sessions signed out.</response>
    [HttpPost("auth/sessions/revoke-others")]
    [ProducesResponseType<RevokedSessionsResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<RevokedSessionsResponse>> RevokeOthers() =>
        Ok(new RevokedSessionsResponse(await Send(new RevokeOtherSessionsCommand(Request.Cookies[RefreshCookie.Name]))));
}

/// <summary>Result of signing out other sessions.</summary>
/// <param name="Revoked">How many sessions were signed out.</param>
public sealed record RevokedSessionsResponse(int Revoked);

/// <summary>The signed-in user's profile, preferences, landing dashboard and user lookup.</summary>
[Tags("Account")]
public sealed class MeController : ApiControllerBase
{
    /// <summary>Returns the signed-in user's profile, global roles and permissions.</summary>
    [HttpGet("me")]
    [ProducesResponseType<UserProfileDto>(StatusCodes.Status200OK)]
    public Task<UserProfileDto> Me() => Send(new GetMyProfileQuery());

    /// <summary>Updates the display name.</summary>
    /// <response code="204">Saved.</response>
    [HttpPut("me/profile")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> UpdateProfile(UpdateProfileRequest r)
    {
        await Send(new UpdateMyProfileCommand(r.DisplayName));
        return NoContent();
    }

    /// <summary>Returns time zone, locale and theme preferences.</summary>
    [HttpGet("me/preferences")]
    [ProducesResponseType<PreferencesDto>(StatusCodes.Status200OK)]
    public Task<PreferencesDto> Preferences() => Send(new GetMyPreferencesQuery());

    /// <summary>Saves time zone, locale and theme (<c>light</c>, <c>dark</c> or <c>system</c>).</summary>
    /// <response code="204">Saved.</response>
    [HttpPut("me/preferences")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> UpdatePreferences(UpdatePreferencesRequest r)
    {
        await Send(new UpdateMyPreferencesCommand(r.TimeZone, r.Locale, r.Theme));
        return NoContent();
    }

    /// <summary>Counts shown after sign-in: projects I belong to, projects I can request, and pending requests.</summary>
    [HttpGet("me/access-summary")]
    [ProducesResponseType<AccessSummaryDto>(StatusCodes.Status200OK)]
    public Task<AccessSummaryDto> AccessSummary() => Send(new GetAccessSummaryQuery());

    /// <summary>Searches active users by name or email (for invitations and assignments).</summary>
    /// <param name="term">At least 2 characters of a name or email.</param>
    [HttpGet("users/search")]
    [ProducesResponseType<IReadOnlyList<UserSummary>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<UserSummary>> SearchUsers([FromQuery] string? term) => Send(new SearchUsersQuery(term));

    /// <summary>Personal dashboard: my projects, documents, gaps, learning progress and recent activity.</summary>
    [HttpGet("dashboard")]
    [ProducesResponseType<DashboardDto>(StatusCodes.Status200OK)]
    public Task<DashboardDto> Dashboard() => Send(new GetDashboardQuery());
}
