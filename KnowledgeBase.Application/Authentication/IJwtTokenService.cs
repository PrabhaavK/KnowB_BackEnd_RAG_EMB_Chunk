using KnowledgeBase.Domain.Entities;

namespace KnowledgeBase.Application.Authentication;

public interface IJwtTokenService
{
    JwtTokenResult GenerateToken(User user);
}
