using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using KnowledgeBase.Application.Abstractions.Documents;
using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Common;
using KnowledgeBase.Domain.Entities.Operations;
using KnowledgeBase.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Infrastructure.Operations;

/// <summary>Writes audit rows through an independent context so a failed request's pending changes are never committed.</summary>
public sealed class SqlAuditWriter(IDbContextFactory<ApplicationDbContext> factory, ICorrelationContext correlation,
    IClock clock, ILogger<SqlAuditWriter> logger) : IAuditWriter
{
    public async Task WriteAsync(AuditEntry entry, CancellationToken ct = default)
    {
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var detail = entry.Detail is null ? null : JsonSerializer.Serialize(entry.Detail, Json.Options);
            db.AuditLogs.Add(AuditLog.Record(entry.ProjectId, entry.ActorUserId, entry.Action, entry.EntityType, entry.EntityKey,
                entry.Outcome, correlation.CorrelationId, clock.UtcNow, detail));
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            // Audit failures are logged but never break the business operation.
            logger.LogError(ex, "Failed to write audit record {Action}", entry.Action);
        }
    }
}

public sealed class StorageOptions
{
    public const string Section = "Storage";
    public string RootPath { get; set; } = "App_Data/files";
    public string MailPath { get; set; } = "App_Data/mail";
}

/// <summary>
/// Private local storage with opaque generated keys (yyyy/MM/{guid}). Hash is computed while streaming.
/// Never exposed as static files; downloads go through authorized API endpoints.
/// </summary>
public sealed partial class LocalFileStore : IFileStore
{
    [GeneratedRegex(@"^\d{4}/\d{2}/[a-f0-9]{32}$")]
    private static partial Regex KeyPattern();

    private readonly string _root;

    public LocalFileStore(IOptions<StorageOptions> options, IHostEnvironment env)
    {
        var configured = options.Value.RootPath;
        _root = Path.GetFullPath(Path.IsPathRooted(configured) ? configured : Path.Combine(env.ContentRootPath, configured));
        Directory.CreateDirectory(Path.Combine(_root, "tmp"));
    }

    public string Root => _root;

    public async Task<StoredFile> SaveAsync(Stream content, long maxBytes, CancellationToken ct)
    {
        var tmp = Path.Combine(_root, "tmp", Guid.NewGuid().ToString("N"));
        long total = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            await using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await content.ReadAsync(buffer, ct)) > 0)
                {
                    total += read;
                    if (total > maxBytes) throw ValidationException.For("file", $"File exceeds the {maxBytes / 1024 / 1024} MB limit.");
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }
            if (total == 0) throw ValidationException.For("file", "The file is empty.");

            var now = DateTime.UtcNow;
            var key = $"{now:yyyy}/{now:MM}/{Guid.NewGuid():N}";
            var final = PathFor(key);
            Directory.CreateDirectory(Path.GetDirectoryName(final)!);
            File.Move(tmp, final);
            return new StoredFile(key, total, hash.GetHashAndReset());
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    public Task<Stream> OpenReadAsync(string storageKey, CancellationToken ct)
    {
        var path = PathFor(storageKey);
        if (!File.Exists(path)) throw new NotFoundException("Stored file not found.");
        return Task.FromResult<Stream>(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true));
    }

    public Task DeleteAsync(string storageKey, CancellationToken ct)
    {
        var path = PathFor(storageKey);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string storageKey, CancellationToken ct) => Task.FromResult(File.Exists(PathFor(storageKey)));

    /// <summary>Stored keys older than the threshold (for orphan reconciliation).</summary>
    public IEnumerable<string> EnumerateKeysOlderThan(DateTime utc)
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(_root, file).Replace('\\', '/');
            if (!KeyPattern().IsMatch(rel)) continue;
            if (File.GetCreationTimeUtc(file) < utc) yield return rel;
        }
    }

    private string PathFor(string key)
    {
        if (!KeyPattern().IsMatch(key)) throw new InvalidOperationException("Invalid storage key.");
        var full = Path.GetFullPath(Path.Combine(_root, key));
        if (!full.StartsWith(_root, StringComparison.Ordinal)) throw new InvalidOperationException("Invalid storage key.");
        return full;
    }
}

/// <summary>Local development mail sink: writes HTML files to App_Data/mail. Configure a real provider for production.</summary>
public sealed class DevEmailSender(IOptions<StorageOptions> options, IHostEnvironment env, ILogger<DevEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct = default)
    {
        var configured = options.Value.MailPath;
        var dir = Path.GetFullPath(Path.IsPathRooted(configured) ? configured : Path.Combine(env.ContentRootPath, configured));
        Directory.CreateDirectory(dir);
        var safe = new string(subject.Where(char.IsLetterOrDigit).Take(40).ToArray());
        var file = Path.Combine(dir, $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{safe}.html");
        var html = $"<html><body><p><b>To:</b> {System.Net.WebUtility.HtmlEncode(to)}<br/><b>Subject:</b> {System.Net.WebUtility.HtmlEncode(subject)}</p><hr/>{htmlBody}</body></html>";
        await File.WriteAllTextAsync(file, html, ct);
        logger.LogInformation("Dev email for {Recipient} written to {File}", to, file);
    }
}
