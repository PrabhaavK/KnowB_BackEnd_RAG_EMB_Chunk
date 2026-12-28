using System.Text;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Persistence;
using KnowledgeBase.Persistence.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Infrastructure.Identity;

/// <summary>ASP.NET Core Identity adapter: hashing, lockout, email confirmation, reset tokens and refresh-token rotation.</summary>
public sealed class IdentityService(
    UserManager<ApplicationUser> users,
    RoleManager<ApplicationRole> roles,
    ApplicationDbContext db,
    TokenService tokens,
    IEmailSender email,
    IAuditWriter audit,
    IOptions<AuthOptions> authOptions,
    IOptions<ClientOptions> clientOptions,
    ILogger<IdentityService> logger) : IIdentityService
{
    private readonly AuthOptions _auth = authOptions.Value;
    private readonly string _client = clientOptions.Value.BaseUrl.TrimEnd('/');

    public async Task<RegisterResult> RegisterAsync(string emailAddress, string displayName, string password, CancellationToken ct)
    {
        if (await users.FindByEmailAsync(emailAddress) is not null)
            throw ValidationException.For("email", "An account with this email already exists. Sign in or reset your password.");

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = emailAddress,
            Email = emailAddress,
            DisplayName = displayName,
            EmailConfirmed = !_auth.RequireConfirmedEmail,
            IsActive = !_auth.RequireAdminApproval,
            CreatedUtc = DateTime.UtcNow,
            LockoutEnabled = true
        };
        var result = await users.CreateAsync(user, password);
        ThrowIfFailed(result, "password");
        await users.AddToRoleAsync(user, SystemRoles.User);

        if (_auth.RequireConfirmedEmail) await SendConfirmationAsync(user, ct);
        await audit.WriteAsync(new AuditEntry("Register", "User", user.Id.ToString(), AuditOutcome.Success, ActorUserId: user.Id), ct);
        return new RegisterResult(user.Id, _auth.RequireConfirmedEmail, _auth.RequireAdminApproval);
    }

    public async Task ConfirmEmailAsync(Guid userId, string token, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw ValidationException.For("token", "Invalid or expired verification link.");
        var result = await users.ConfirmEmailAsync(user, Decode(token));
        if (!result.Succeeded) throw ValidationException.For("token", "Invalid or expired verification link.");
        await audit.WriteAsync(new AuditEntry("ConfirmEmail", "User", user.Id.ToString(), AuditOutcome.Success, ActorUserId: user.Id), ct);
    }

    public async Task ResendConfirmationAsync(string emailAddress, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(emailAddress);
        if (user is { EmailConfirmed: false }) await SendConfirmationAsync(user, ct);
    }

    public async Task<AuthResult> LoginAsync(string emailAddress, string password, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(emailAddress);
        if (user is null)
        {
            await audit.WriteAsync(new AuditEntry("Login", "User", "-", AuditOutcome.Denied, Detail: new { reason = "unknown_account" }), ct);
            throw new AuthenticationFailedException("invalid_credentials", "Invalid email or password.");
        }
        if (await users.IsLockedOutAsync(user))
        {
            await audit.WriteAsync(new AuditEntry("Login", "User", user.Id.ToString(), AuditOutcome.Denied, ActorUserId: user.Id, Detail: new { reason = "locked_out" }), ct);
            throw new AuthenticationFailedException("locked_out", "Too many failed attempts. Try again in a few minutes.");
        }
        if (!await users.CheckPasswordAsync(user, password))
        {
            await users.AccessFailedAsync(user);
            await audit.WriteAsync(new AuditEntry("Login", "User", user.Id.ToString(), AuditOutcome.Denied, ActorUserId: user.Id, Detail: new { reason = "bad_password" }), ct);
            throw new AuthenticationFailedException("invalid_credentials", "Invalid email or password.");
        }
        if (_auth.RequireConfirmedEmail && !user.EmailConfirmed)
            throw new AuthenticationFailedException("email_not_confirmed", "Confirm your email address before signing in.");
        if (!user.IsActive)
            throw new AuthenticationFailedException("account_pending_approval", "Your account is awaiting administrator approval or has been deactivated.");

        await users.ResetAccessFailedCountAsync(user);
        var result = await IssueAsync(user, Guid.NewGuid(), ct);
        await audit.WriteAsync(new AuditEntry("Login", "User", user.Id.ToString(), AuditOutcome.Success, ActorUserId: user.Id), ct);
        return result;
    }

    public async Task<AuthResult> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) throw new AuthenticationFailedException("session_expired", "Please sign in again.");
        var hash = TokenService.Hash(refreshToken);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var stored = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct)
                     ?? throw new AuthenticationFailedException("session_expired", "Please sign in again.");
        var now = DateTime.UtcNow;

        if (stored.RevokedUtc is not null)
        {
            var benignRace = stored.ReplacedById is not null && (now - stored.RevokedUtc.Value).TotalSeconds <= _auth.RefreshReuseGraceSeconds;
            if (!benignRace)
            {
                // Reuse of a rotated token: revoke the whole family.
                await RevokeFamilyAsync(stored.FamilyId, now, ct);
                await tx.CommitAsync(ct);
                await audit.WriteAsync(new AuditEntry("RefreshReuse", "User", stored.UserId.ToString(), AuditOutcome.Denied, ActorUserId: stored.UserId), ct);
                throw new AuthenticationFailedException("session_expired", "Please sign in again.");
            }
        }
        if (stored.ExpiresUtc <= now) throw new AuthenticationFailedException("session_expired", "Please sign in again.");

        var user = await users.FindByIdAsync(stored.UserId.ToString());
        if (user is null || !user.IsActive) throw new AuthenticationFailedException("session_expired", "Please sign in again.");

        var result = await IssueAsync(user, stored.FamilyId, ct, rotateFrom: stored);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task LogoutAsync(string? refreshToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return;
        var hash = TokenService.Hash(refreshToken);
        var stored = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored is null) return;
        await RevokeFamilyAsync(stored.FamilyId, DateTime.UtcNow, ct);
        await audit.WriteAsync(new AuditEntry("Logout", "User", stored.UserId.ToString(), AuditOutcome.Success, ActorUserId: stored.UserId), ct);
    }

    public async Task ForgotPasswordAsync(string emailAddress, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(emailAddress);
        if (user is null || !user.EmailConfirmed) return; // never reveal account existence
        var token = Encode(await users.GeneratePasswordResetTokenAsync(user));
        var link = $"{_client}/auth/reset-password?email={Uri.EscapeDataString(emailAddress)}&token={token}";
        await email.SendAsync(emailAddress, "Reset your KnowledgeHub AI password",
            $"<p>Hello {System.Net.WebUtility.HtmlEncode(user.DisplayName)},</p><p>Use the link below to set a new password. It expires soon.</p><p><a href=\"{link}\">Reset password</a></p><p>If you did not request this, ignore this email.</p>", ct);
        await audit.WriteAsync(new AuditEntry("ForgotPassword", "User", user.Id.ToString(), AuditOutcome.Success, ActorUserId: user.Id), ct);
    }

    public async Task ResetPasswordAsync(string emailAddress, string token, string newPassword, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(emailAddress) ?? throw ValidationException.For("token", "Invalid or expired reset link.");
        var result = await users.ResetPasswordAsync(user, Decode(token), newPassword);
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code == "InvalidToken")) throw ValidationException.For("token", "Invalid or expired reset link.");
            ThrowIfFailed(result, "newPassword");
        }
        await users.SetLockoutEndDateAsync(user, null);
        await RevokeAllAsync(user.Id, ct);
        await audit.WriteAsync(new AuditEntry("ResetPassword", "User", user.Id.ToString(), AuditOutcome.Success, ActorUserId: user.Id), ct);
    }

    public async Task ChangePasswordAsync(Guid userId, string currentPassword, string newPassword, string? currentRefreshToken, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw new NotFoundException("User not found.");
        var result = await users.ChangePasswordAsync(user, currentPassword, newPassword); // also rotates the security stamp
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code == "PasswordMismatch")) throw ValidationException.For("currentPassword", "Current password is incorrect.");
            ThrowIfFailed(result, "newPassword");
        }
        var revoked = await RevokeOtherSessionsAsync(userId, currentRefreshToken, ct);
        await audit.WriteAsync(new AuditEntry("ChangePassword", "User", user.Id.ToString(), AuditOutcome.Success, ActorUserId: user.Id,
            Detail: new { otherSessionsRevoked = revoked }), ct);
    }

    public async Task<IReadOnlyList<SessionDto>> ListSessionsAsync(Guid userId, string? currentRefreshToken, CancellationToken ct)
    {
        var currentFamily = await CurrentFamilyAsync(userId, currentRefreshToken, ct);
        var now = DateTime.UtcNow;
        var rows = await db.RefreshTokens.AsNoTracking()
            .Where(t => t.UserId == userId)
            .GroupBy(t => t.FamilyId)
            .Select(g => new
            {
                Family = g.Key,
                SignedIn = g.Min(t => t.CreatedUtc),
                LastActive = g.Max(t => t.CreatedUtc),
                Expires = g.Where(t => t.RevokedUtc == null).Max(t => (DateTime?)t.ExpiresUtc)
            })
            .Where(x => x.Expires != null && x.Expires > now)
            .OrderByDescending(x => x.LastActive)
            .ToListAsync(ct);
        return rows.Select(r => new SessionDto(r.Family, r.SignedIn, r.LastActive, r.Expires!.Value, r.Family == currentFamily)).ToList();
    }

    public async Task<int> RevokeOtherSessionsAsync(Guid userId, string? currentRefreshToken, CancellationToken ct)
    {
        var keep = await CurrentFamilyAsync(userId, currentRefreshToken, ct);
        var now = DateTime.UtcNow;
        var others = await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedUtc == null && (keep == null || t.FamilyId != keep)).ToListAsync(ct);
        foreach (var t in others) t.RevokedUtc = now;
        await db.SaveChangesAsync(ct);
        return others.Select(t => t.FamilyId).Distinct().Count();
    }

    private async Task<Guid?> CurrentFamilyAsync(Guid userId, string? refreshToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return null;
        var hash = TokenService.Hash(refreshToken);
        return await db.RefreshTokens.AsNoTracking().Where(t => t.TokenHash == hash && t.UserId == userId)
            .Select(t => (Guid?)t.FamilyId).FirstOrDefaultAsync(ct);
    }

    public async Task<UserProfileDto> GetProfileAsync(Guid userId, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw new NotFoundException("User not found.");
        var (roleNames, permissions) = await RolesAndPermissionsAsync(user);
        return ToDto(user, roleNames, permissions);
    }

    public async Task UpdateProfileAsync(Guid userId, string displayName, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw new NotFoundException("User not found.");
        user.DisplayName = displayName;
        ThrowIfFailed(await users.UpdateAsync(user), "displayName");
    }

    // ───────────── helpers ─────────────

    private async Task<AuthResult> IssueAsync(ApplicationUser user, Guid familyId, CancellationToken ct, Persistence.Identity.RefreshToken? rotateFrom = null)
    {
        var (roleNames, permissions) = await RolesAndPermissionsAsync(user);
        var (access, accessExpires) = tokens.CreateAccessToken(user.Id, user.Email!, user.DisplayName, roleNames, permissions, user.SecurityStamp);
        var (refresh, hash, refreshExpires) = tokens.CreateRefreshToken();

        var entity = new Persistence.Identity.RefreshToken
        {
            UserId = user.Id,
            TokenHash = hash,
            FamilyId = familyId,
            CreatedUtc = DateTime.UtcNow,
            ExpiresUtc = refreshExpires
        };
        db.RefreshTokens.Add(entity);
        await db.SaveChangesAsync(ct);
        if (rotateFrom is not null)
        {
            rotateFrom.RevokedUtc ??= DateTime.UtcNow;
            rotateFrom.ReplacedById ??= entity.Id;
            await db.SaveChangesAsync(ct);
        }
        return new AuthResult(access, accessExpires, refresh, refreshExpires, ToDto(user, roleNames, permissions));
    }

    private async Task<(IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions)> RolesAndPermissionsAsync(ApplicationUser user)
    {
        var roleNames = (await users.GetRolesAsync(user)).ToList();
        var permissions = new HashSet<string>();
        foreach (var roleName in roleNames)
        {
            var role = await roles.FindByNameAsync(roleName);
            if (role is null) continue;
            foreach (var c in await roles.GetClaimsAsync(role))
                if (c.Type == SystemPermissions.ClaimType) permissions.Add(c.Value);
        }
        return (roleNames, permissions.ToList());
    }

    private static UserProfileDto ToDto(ApplicationUser u, IReadOnlyList<string> roleNames, IReadOnlyList<string> permissions) =>
        new(u.Id, u.Email ?? "", u.DisplayName, roleNames, permissions, u.IsActive, u.EmailConfirmed, u.CreatedUtc);

    private async Task RevokeFamilyAsync(Guid familyId, DateTime now, CancellationToken ct)
    {
        var family = await db.RefreshTokens.Where(t => t.FamilyId == familyId && t.RevokedUtc == null).ToListAsync(ct);
        foreach (var t in family) t.RevokedUtc = now;
        await db.SaveChangesAsync(ct);
    }

    internal async Task RevokeAllAsync(Guid userId, CancellationToken ct)
    {
        var active = await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedUtc == null).ToListAsync(ct);
        foreach (var t in active) t.RevokedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    private async Task SendConfirmationAsync(ApplicationUser user, CancellationToken ct)
    {
        var token = Encode(await users.GenerateEmailConfirmationTokenAsync(user));
        var link = $"{_client}/auth/verify?userId={user.Id}&token={token}";
        await email.SendAsync(user.Email!, "Confirm your KnowledgeHub AI account",
            $"<p>Hello {System.Net.WebUtility.HtmlEncode(user.DisplayName)},</p><p>Confirm your email address to continue:</p><p><a href=\"{link}\">Confirm email</a></p>", ct);
        logger.LogInformation("Confirmation email queued for user {UserId}", user.Id);
    }

    private static string Encode(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    private static string Decode(string token)
    {
        try { return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(token)); }
        catch (FormatException) { throw ValidationException.For("token", "Invalid or expired link."); }
    }

    private static void ThrowIfFailed(IdentityResult result, string field)
    {
        if (result.Succeeded) return;
        throw new ValidationException(new Dictionary<string, string[]> { [field] = result.Errors.Select(e => e.Description).ToArray() });
    }
}
