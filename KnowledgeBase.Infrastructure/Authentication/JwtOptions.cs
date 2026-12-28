namespace KnowledgeBase.Infrastructure.Authentication;

public sealed record JwtOptions(
    string Issuer,
    string Audience,
    string SigningKey,
    int ExpirationMinutes);
