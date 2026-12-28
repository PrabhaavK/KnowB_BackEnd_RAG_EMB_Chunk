using KnowledgeBase.Application.Abstractions.Persistence;
using KnowledgeBase.Persistence.Jobs;
using KnowledgeBase.Persistence.Queries;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace KnowledgeBase.Persistence;

public static class DependencyInjection
{
    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
                               ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");

        void Configure(DbContextOptionsBuilder options) =>
            options.UseSqlServer(connectionString, sql =>
            {
                sql.MigrationsHistoryTable("__EFMigrationsHistory", "ops");
                sql.MigrationsAssembly(typeof(ApplicationDbContext).Assembly.FullName);
                sql.CommandTimeout(60);
            })
            // MARS is on in the connection string; explicit transactions handle rollback, so this warning is noise.
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.SqlServerEventId.SavepointsDisabledBecauseOfMARS));

        // Factory (singleton) for independent short-lived contexts (audit writer, workers) + scoped request context.
        services.AddDbContextFactory<ApplicationDbContext>(Configure);
        services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContext());
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());

        services.AddSingleton(new SqlConnectionFactory(connectionString));
        services.AddSingleton<IJobStore, SqlJobStore>();
        services.AddSingleton<SqlOutboxStore>();
        services.AddSingleton<IReportQueries, ReportQueries>();
        services.AddScoped<DatabaseInitializer>();
        return services;
    }
}

/// <summary>Used by `dotnet ef` at design time.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var cs = Environment.GetEnvironmentVariable("KNOWLEDGEBASE_CONNECTION")
                 ?? "Server=(LocalDB)\\MSSQLLocalDB;Database=KnowledgeBase;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True";
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(cs, sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", "ops"))
            .Options;
        return new ApplicationDbContext(options);
    }
}
