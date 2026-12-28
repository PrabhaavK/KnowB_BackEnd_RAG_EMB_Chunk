using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using KnowledgeBase.Application.Authentication;
using KnowledgeBase.Domain.Entities;
using KnowledgeBase.Infrastructure;
using KnowledgeBase.Infrastructure.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace KnowledgeBase.Tests.Authentication;

public class JwtTokenServiceTests
{
    [Fact]
    public void GenerateToken_CreatesSignedTokenWithUserClaims()
    {
        const string issuer = "KnowledgeBase.API";
        const string audience = "KnowledgeBase.Client";
        const string signingKey = "test-signing-key-that-is-at-least-32-bytes";
        var service = new JwtTokenService(
            new JwtOptions(issuer, audience, signingKey, ExpirationMinutes: 30));
        var user = new User
        {
            Id = 42,
            Username = "test-user",
            Email = "test@example.com",
            UserRoles =
            [
                new UserRole
                {
                    UserId = 42,
                    RoleId = 1,
                    Role = new Role { Id = 1, Name = "Admin" }
                }
            ]
        };

        var result = service.GenerateToken(user);
        var principal = new JwtSecurityTokenHandler().ValidateToken(
            result.AccessToken,
            new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = issuer,
                ValidateAudience = true,
                ValidAudience = audience,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(
                    Encoding.UTF8.GetBytes(signingKey)),
                ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero
            },
            out var validatedToken);

        Assert.IsType<JwtSecurityToken>(validatedToken);
        Assert.Equal("42", principal.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.Equal("test-user", principal.FindFirstValue(ClaimTypes.Name));
        Assert.Equal("test@example.com", principal.FindFirstValue(ClaimTypes.Email));
        Assert.Equal("Admin", principal.FindFirstValue(ClaimTypes.Role));
        Assert.True(result.ExpiresAtUtc > DateTimeOffset.UtcNow);
    }

    [Fact]
    public void AddInfrastructure_LoadsJwtOptionsFromConfiguration()
    {
        const string signingKey = "test-signing-key-that-is-at-least-32-bytes";
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = "KnowledgeBase.API",
                ["Jwt:Audience"] = "KnowledgeBase.Client",
                ["Jwt:SigningKey"] = signingKey,
                ["Jwt:ExpirationMinutes"] = "30"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddInfrastructure(configuration);

        using var provider = services.BuildServiceProvider();
        var tokenService = provider.GetRequiredService<IJwtTokenService>();
        var result = tokenService.GenerateToken(new User
        {
            Id = 42,
            Username = "test-user",
            Email = "test@example.com",
            UserRoles =
            [
                new UserRole
                {
                    UserId = 42,
                    RoleId = 1,
                    Role = new Role { Id = 1, Name = "Admin" }
                }
            ]
        });

        var token = new JwtSecurityTokenHandler().ReadJwtToken(result.AccessToken);
        Assert.Equal("KnowledgeBase.API", token.Issuer);
        Assert.Equal("KnowledgeBase.Client", Assert.Single(token.Audiences));
        Assert.Equal(DateTimeOffset.UtcNow.AddMinutes(30).DateTime, result.ExpiresAtUtc.DateTime, precision: TimeSpan.FromSeconds(5));
    }
}
