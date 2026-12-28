using System.Text.Json;
using System.Text.Json.Serialization;

namespace KnowledgeBase.Application.Common;

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total)
{
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);
}

public static class Paging
{
    public static (int Page, int Size) Normalize(int page, int size, int max = 100) =>
        (Math.Max(1, page), Math.Clamp(size <= 0 ? 20 : size, 1, max));
}

public sealed class NotFoundException(string message) : Exception(message);

public sealed class ForbiddenException(string message = "You do not have access to this resource.") : Exception(message);

public sealed class ConflictException(string message) : Exception(message);

/// <summary>Authentication failure with a stable, safe code (e.g. invalid_credentials, account_pending_approval).</summary>
public sealed class AuthenticationFailedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class ValidationException(IReadOnlyDictionary<string, string[]> errors)
    : Exception("One or more validation errors occurred.")
{
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;

    public static ValidationException For(string field, string message) =>
        new(new Dictionary<string, string[]> { [field] = [message] });
}

/// <summary>Custom lightweight validator (no third-party dependency).</summary>
public interface IValidator<in T>
{
    IEnumerable<(string Field, string Message)> Validate(T instance);
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string? json) =>
        string.IsNullOrWhiteSpace(json) ? default : JsonSerializer.Deserialize<T>(json, Options);
}

/// <summary>Citation as shown to clients. Content is omitted when the source is no longer authorized.</summary>
public sealed record CitationDto(int Ordinal, long ChunkId, long DocumentId, long VersionId, string DocumentTitle,
    int VersionNo, string Location, decimal? Score, bool Available);
