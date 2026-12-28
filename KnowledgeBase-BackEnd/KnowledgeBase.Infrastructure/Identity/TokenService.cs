using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace KnowledgeBase.Infrastructure.Identity;

/// <summary>Short-lived JWT access tokens + high-entropy opaque refresh tokens (only hashes are persisted).</summary>
public sealed class TokenService(IOptions<JwtOptions> options)
{
    private readonly JwtOptions _options = options.Value;

    public static SymmetricSecurityKey CreateKey(string signingKey)
    {
        if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
            throw new InvalidOperationException("Jwt:SigningKey must be at least 32 bytes. Set it with `dotnet user-secrets set \"Jwt:SigningKey\" \"<random>\"`.");
        return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));
    }

    /// <summary>Claim carrying a short fingerprint of the user's Identity security stamp.</summary>
    public const string StampClaim = "sstamp";

    /// <summary>Non-reversible fingerprint of the security stamp (the stamp itself never leaves the server).</summary>
    public static string StampFingerprint(string? securityStamp) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(securityStamp ?? string.Empty)))[..16];

    public (string Token, DateTime ExpiresUtc) CreateAccessToken(Guid userId, string email, string displayName,
        IEnumerable<string> roles, IEnumerable<string> permissions, string? securityStamp = null)
    {
        var expires = DateTime.UtcNow.AddMinutes(Math.Clamp(_options.ExpirationMinutes, 5, 24 * 60));
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(JwtRegisteredClaimNames.Email, email),
            new("name", displayName),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            // Password change, deactivation or role change rotates the stamp → existing access tokens stop working.
            new(StampClaim, StampFingerprint(securityStamp))
        };
        claims.AddRange(roles.Distinct().Select(r => new Claim("role", r)));
        claims.AddRange(permissions.Distinct().Select(p => new Claim("perm", p)));

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            Subject = new ClaimsIdentity(claims),
            Expires = expires,
            NotBefore = DateTime.UtcNow.AddSeconds(-5),
            SigningCredentials = new SigningCredentials(CreateKey(_options.SigningKey), SecurityAlgorithms.HmacSha256)
        };
        return (new JsonWebTokenHandler().CreateToken(descriptor), expires);
    }

    public (string Token, byte[] Hash, DateTime ExpiresUtc) CreateRefreshToken()
    {
        var token = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(64));
        return (token, Hash(token), DateTime.UtcNow.AddDays(Math.Clamp(_options.RefreshTokenDays, 1, 90)));
    }

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
