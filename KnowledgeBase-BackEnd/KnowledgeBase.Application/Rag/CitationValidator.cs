using System.Text.RegularExpressions;

namespace KnowledgeBase.Application.Rag;

/// <summary>
/// Maps model citation markers ([n], [n, m], [n][m]) to retrieved evidence. Markers that do not refer to
/// supplied evidence are removed; citations are renumbered by first appearance so the UI shows [1..k].
/// Generated identifiers are never trusted.
/// </summary>
public static partial class CitationValidator
{
    [GeneratedRegex(@"\[(\d{1,3}(?:\s*,\s*\d{1,3})*)\]")]
    private static partial Regex MarkerRegex();

    public sealed record Result(string Text, IReadOnlyList<int> UsedEvidenceIndexes, int InvalidMarkers)
    {
        public bool IsGrounded => UsedEvidenceIndexes.Count > 0;
    }

    /// <param name="text">Model output.</param>
    /// <param name="evidenceCount">Number of evidence passages supplied (1-based ids).</param>
    public static Result Validate(string text, int evidenceCount)
    {
        var order = new List<int>();          // evidence index (1-based) in order of first use
        var invalid = 0;

        var rewritten = MarkerRegex().Replace(text ?? string.Empty, match =>
        {
            var numbers = match.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var kept = new List<int>();
            foreach (var n in numbers)
            {
                if (!int.TryParse(n, out var id) || id < 1 || id > evidenceCount) { invalid++; continue; }
                if (!order.Contains(id)) order.Add(id);
                var display = order.IndexOf(id) + 1;
                if (!kept.Contains(display)) kept.Add(display);
            }
            return kept.Count == 0 ? string.Empty : string.Concat(kept.Select(k => $"[{k}]"));
        });

        rewritten = Regex.Replace(rewritten, @"[ \t]+([.,;:])", "$1").Trim();
        return new Result(rewritten, order, invalid);
    }

    public static bool IsAbstention(string text) =>
        text.Contains("couldn't find this in the authorized project knowledge base", StringComparison.OrdinalIgnoreCase);
}
