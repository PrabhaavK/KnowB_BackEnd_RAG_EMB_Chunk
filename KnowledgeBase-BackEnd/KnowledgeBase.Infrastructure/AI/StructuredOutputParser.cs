using System.Text.Json;
using KnowledgeBase.Application.Common;

namespace KnowledgeBase.Infrastructure.AI;

/// <summary>Extracts and deserializes a JSON object from model output (tolerates code fences and leading prose).</summary>
public static class StructuredOutputParser
{
    public static bool TryParse<T>(string? text, out T? value, out string? error) where T : class
    {
        value = null;
        error = null;
        if (string.IsNullOrWhiteSpace(text)) { error = "empty output"; return false; }

        var s = text.Trim();
        if (s.StartsWith("```"))
        {
            var firstNewline = s.IndexOf('\n');
            var lastFence = s.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNewline > 0 && lastFence > firstNewline) s = s[(firstNewline + 1)..lastFence];
        }
        var start = s.IndexOf('{');
        var end = s.LastIndexOf('}');
        if (start < 0 || end <= start) { error = "no JSON object found"; return false; }

        try
        {
            value = JsonSerializer.Deserialize<T>(s[start..(end + 1)], Json.Options);
            if (value is null) { error = "null JSON"; return false; }
            return true;
        }
        catch (JsonException ex)
        {
            error = ex.Message.Length > 200 ? ex.Message[..200] : ex.Message;
            return false;
        }
    }
}
