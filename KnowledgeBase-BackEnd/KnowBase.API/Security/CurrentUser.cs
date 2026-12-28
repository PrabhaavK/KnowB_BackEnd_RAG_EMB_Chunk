using System.Security.Claims;
using KnowledgeBase.Application.Abstractions.Security;
using KnowledgeBase.Domain.Enums;

namespace KnowBase.API.Security;

/// <summary>Principal adapter over the validated JWT. Project-level checks stay in Application.</summary>
public sealed class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true && UserId != Guid.Empty;

    public Guid UserId => Guid.TryParse(Principal?.FindFirstValue("sub"), out var id) ? id : Guid.Empty;

    public string? Email => Principal?.FindFirstValue("email");

    public string? DisplayName => Principal?.FindFirstValue("name");

    public bool IsInRole(string role) => Principal?.Claims.Any(c => c.Type == "role" && c.Value == role) == true;

    public bool HasPermission(string permission) =>
        Principal?.Claims.Any(c => c.Type == SystemPermissions.ClaimType && c.Value == permission) == true;
}

public static class Policies
{
    public const string AuthRateLimit = "auth";
    public const string ChatRateLimit = "chat";
    public const string UploadRateLimit = "upload";
}

/// <summary>Refresh token lives in a Secure, HttpOnly, SameSite=Strict cookie scoped to the auth endpoints.</summary>
public static class RefreshCookie
{
    public const string Name = "kh_refresh";
    public const string Path = "/api/v1/auth";

    public static void Set(HttpResponse response, string token, DateTime expiresUtc) =>
        response.Cookies.Append(Name, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = Path,
            Expires = expiresUtc,
            IsEssential = true
        });

    public static void Clear(HttpResponse response) =>
        response.Cookies.Delete(Name, new CookieOptions { Path = Path, Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict });
}
