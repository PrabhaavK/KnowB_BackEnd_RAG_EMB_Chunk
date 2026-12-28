using System.Reflection;
using System.Text.RegularExpressions;
using Dapper;
using KnowledgeBase.Persistence.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KnowledgeBase.Persistence;

/// <summary>
/// Creates/migrates the schema and applies programmable objects (procedures, views).
/// If EF migrations exist they are applied; otherwise the model is created directly (first-run convenience).
/// For production, generate an idempotent script (see scripts/migrate.ps1) and run it with a DDL login.
/// </summary>
public sealed partial class DatabaseInitializer(ApplicationDbContext db, SqlConnectionFactory connections, ILogger<DatabaseInitializer> logger)
{
    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoSeparator();

    public async Task InitializeAsync(CancellationToken ct)
    {
        if (db.Database.GetMigrations().Any())
        {
            logger.LogInformation("Applying EF Core migrations…");
            await db.Database.MigrateAsync(ct);
        }
        else
        {
            logger.LogInformation("No migrations found — ensuring database is created from the model.");
            var created = await db.Database.EnsureCreatedAsync(ct);
            if (!created)
            {
                // EnsureCreated does nothing when the database already has tables. Make sure they are ours.
                await using var check = await connections.OpenAsync(ct);
                var ours = await check.ExecuteScalarAsync<int>(new CommandDefinition(
                    "SELECT CASE WHEN OBJECT_ID(N'ops.Jobs', N'U') IS NOT NULL AND OBJECT_ID(N'kb.Documents', N'U') IS NOT NULL THEN 1 ELSE 0 END",
                    cancellationToken: ct));
                if (ours == 0)
                    throw new InvalidOperationException(
                        $"Database '{check.Database}' already exists but does not contain the KnowledgeHub schema (ops/kb/...). " +
                        "It was probably created by another app. Either drop it (scripts/reset-db.ps1) or point " +
                        "ConnectionStrings:DefaultConnection at a new database name, then start the API again.");
            }
        }

        var assembly = Assembly.GetExecutingAssembly();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)).Order())
        {
            await using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            var script = await reader.ReadToEndAsync(ct);
            await using var connection = await connections.OpenAsync(ct);
            foreach (var batch in GoSeparator().Split(script).Where(b => !string.IsNullOrWhiteSpace(b)))
                await connection.ExecuteAsync(new CommandDefinition(batch, cancellationToken: ct));
            logger.LogInformation("Applied SQL objects from {Script}", name);
        }
    }
}
