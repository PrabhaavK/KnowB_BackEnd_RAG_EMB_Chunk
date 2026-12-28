using KnowledgeBase.Persistence.DbContexts;
using KnowledgeBase.Persistence.Jobs;
using KnowledgeBase.Application.Abstractions;
using KnowledgeBase.Persistence.Seeding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KnowledgeBase.Persistence;

public static class DependencyInjection
{
    public static IServiceCollection AddPersistence(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException(
                "Connection string 'DefaultConnection' is not configured.");

        services.AddDbContext<ApplicationDbContext>(options =>
            options.UseSqlServer(connectionString));
        services.AddScoped<IApplicationDbContext>(
            provider => provider.GetRequiredService<ApplicationDbContext>());
        services.AddScoped<IDbSeeder, DbSeeder>();
        services.AddScoped<IJobStore, SqlJobStore>();
        services.AddScoped<IOutboxStore, SqlOutboxStore>();
        services.AddScoped<IProjectAccessChecker, SqlProjectAccessChecker>();

        return services;
    }
}
