using KnowBase.API.Contracts.Auth;
using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Application.Authentication;
using KnowledgeBase.Domain.Constants;
using KnowledgeBase.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace KnowBase.API.Controllers;

[Route("api/[controller]")]
[ApiController]
public sealed class AuthController(
    IApplicationDbContext context,
    IJwtTokenService tokenService) : ControllerBase
{
    private static readonly PasswordHasher<User> PasswordHasher = new();

    [HttpPost("login")]
    public async Task<IActionResult> Login(
        LoginRequest request,
        CancellationToken cancellationToken)
    {
        var email = request.Email.Trim();
        var user = await context.Users
            .Include(item => item.UserRoles)
            .ThenInclude(userRole => userRole.Role)
            .SingleOrDefaultAsync(
                item => item.Email == email,
                cancellationToken);

        if (user is null || !user.IsActive)
        {
            return Unauthorized(new { message = "Invalid email or password." });
        }

        var passwordVerification = PasswordHasher.VerifyHashedPassword(
            user,
            user.PasswordHash,
            request.Password);
        if (passwordVerification == PasswordVerificationResult.Failed)
        {
            return Unauthorized(new { message = "Invalid email or password." });
        }

        var roles = user.UserRoles
            .Select(userRole => userRole.Role.Name)
            .ToArray();
        if (!roles.Contains(RoleNames.Admin, StringComparer.Ordinal))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = "This account does not have administrator access."
            });
        }

        if (passwordVerification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = PasswordHasher.HashPassword(user, request.Password);
        }

        user.LastLoginAt = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync(cancellationToken);

        var token = tokenService.GenerateToken(user);
        return Ok(new
        {
            accessToken = token.AccessToken,
            expiresAtUtc = token.ExpiresAtUtc,
            user = new
            {
                id = user.Id,
                email = user.Email,
                fullName = user.FullName,
                roles
            }
        });
    }
}
