using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using KnowledgeBase.Domain.Exceptions;

namespace KnowledgeBase.Domain.ValueObjects;

/// <summary>Immutable SHA-256 identity of content (stored as binary(32)).</summary>
public readonly record struct ContentHash
{
    public byte[] Bytes { get; }

    private ContentHash(byte[] bytes) => Bytes = bytes;

    public static ContentHash From(byte[] bytes)
    {
        if (bytes is null || bytes.Length != 32)
            throw new DomainRuleException("Content hash must be a 32-byte SHA-256 value.");
        return new ContentHash((byte[])bytes.Clone());
    }

    public static ContentHash Of(string text) => new(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public string ToHex() => Convert.ToHexString(Bytes).ToLowerInvariant();

    public bool Matches(byte[] other) => other is { Length: 32 } && CryptographicOperations.FixedTimeEquals(Bytes, other);
}

/// <summary>Traceable location of a chunk inside its source version.</summary>
public sealed record SourceLocation
{
    [JsonPropertyName("pages")] public IReadOnlyList<int>? Pages { get; init; }
    [JsonPropertyName("heading")] public string? Heading { get; init; }
    [JsonPropertyName("startLine")] public int? StartLine { get; init; }
    [JsonPropertyName("endLine")] public int? EndLine { get; init; }

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static SourceLocation FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new SourceLocation();
        try { return JsonSerializer.Deserialize<SourceLocation>(json) ?? new SourceLocation(); }
        catch (JsonException) { return new SourceLocation(); }
    }

    /// <summary>Human label, e.g. "p. 4 · Authentication".</summary>
    public string ToLabel()
    {
        var parts = new List<string>();
        if (Pages is { Count: > 0 })
            parts.Add(Pages.Count == 1 ? $"p. {Pages[0]}" : $"pp. {Pages[0]}–{Pages[^1]}");
        if (StartLine is not null)
            parts.Add(EndLine is not null && EndLine != StartLine ? $"lines {StartLine}–{EndLine}" : $"line {StartLine}");
        if (!string.IsNullOrWhiteSpace(Heading)) parts.Add(Heading!);
        return string.Join(" · ", parts);
    }
}
