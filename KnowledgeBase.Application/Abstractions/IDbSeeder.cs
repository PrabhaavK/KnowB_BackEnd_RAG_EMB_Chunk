namespace KnowledgeBase.Application.Abstractions;

public interface IDbSeeder
{
    Task SeedAsync(CancellationToken ct);
}
