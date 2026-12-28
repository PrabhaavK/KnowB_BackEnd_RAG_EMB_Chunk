namespace KnowledgeBase.Infrastructure.Identity;

public sealed class JwtOptions
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = "KnowledgeBase.API";
    public string Audience { get; set; } = "KnowledgeBase.Client";
    public int ExpirationMinutes { get; set; } = 60;
    public int RefreshTokenDays { get; set; } = 7;

    /// <summary>HMAC key (≥ 32 bytes). Keep it in user-secrets or an environment variable, never in source.</summary>
    public string SigningKey { get; set; } = string.Empty;
}

public sealed class AuthOptions
{
    public const string Section = "Auth";
    public bool RequireConfirmedEmail { get; set; } = true;
    public bool RequireAdminApproval { get; set; } = true;
    public int RefreshReuseGraceSeconds { get; set; } = 15;
}

public sealed class SeedOptions
{
    public const string Section = "Seed";
    public string AdminEmail { get; set; } = "admin@knowledgehub.local";
    public string AdminFullName { get; set; } = "Administrator";
    public string? AdminPassword { get; set; }

    /// <summary>Seeds demo users, projects, documents and KT sessions for testing. Ignored in Production.</summary>
    public bool DemoData { get; set; }

    /// <summary>Password for all demo users (defaults to Demo@12345!).</summary>
    public string? DemoPassword { get; set; }
}

public sealed class ClientOptions
{
    public const string Section = "Client";
    public string BaseUrl { get; set; } = "http://localhost:5173";
}
