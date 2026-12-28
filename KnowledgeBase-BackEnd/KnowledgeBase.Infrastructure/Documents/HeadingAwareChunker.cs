using System.Text;
using KnowledgeBase.Application.Abstractions.Documents;
using KnowledgeBase.Domain.ValueObjects;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Infrastructure.Documents;

public sealed class ChunkingOptions
{
    public const string Section = "Chunking";
    /// <summary>Target size in approximate tokens (≈ 4 characters per token).</summary>
    public int TargetTokens { get; set; } = 500;
    public int OverlapTokens { get; set; } = 75;
    public int MinTokens { get; set; } = 80;
}

/// <summary>
/// Overlapping, heading-aware chunks (≈400–700 tokens with 50–100 overlap). Headings start new chunks when the
/// current chunk is reasonably sized; each chunk carries its section path, page set and line range.
/// </summary>
public sealed class HeadingAwareChunker(IOptions<ChunkingOptions> options) : IChunker
{
    private readonly ChunkingOptions _o = options.Value;

    public string Version => $"hac-v1-{_o.TargetTokens}-{_o.OverlapTokens}";

    public IReadOnlyList<ChunkDraft> Chunk(IReadOnlyList<TextBlock> blocks)
    {
        var maxChars = Math.Max(400, _o.TargetTokens * 4);
        var overlapChars = Math.Clamp(_o.OverlapTokens * 4, 0, maxChars / 2);
        var minChars = Math.Max(100, _o.MinTokens * 4);

        var chunks = new List<ChunkDraft>();
        var sb = new StringBuilder();
        var pages = new SortedSet<int>();
        string? heading = null;
        int? startLine = null, endLine = null;
        var carryOnly = false; // buffer holds only overlap text from the previous chunk

        void Flush(bool carryOverlap)
        {
            var text = sb.ToString().Trim();
            if (text.Length == 0) return;
            var body = heading is null ? text : $"Section: {heading}\n{text}";
            var locator = new SourceLocation
            {
                Pages = pages.Count == 0 ? null : pages.ToList(),
                Heading = heading,
                StartLine = startLine,
                EndLine = endLine
            };
            chunks.Add(new ChunkDraft(chunks.Count, body, EstimateTokens(body), locator.ToJson()));

            var carry = carryOverlap ? Tail(text, overlapChars) : string.Empty;
            sb.Clear();
            if (carry.Length > 0) sb.Append(carry).Append('\n');
            carryOnly = carry.Length > 0;
            var lastPage = pages.Count > 0 ? pages.Max : (int?)null;
            pages.Clear();
            if (carry.Length > 0 && lastPage is not null) pages.Add(lastPage.Value);
            startLine = carry.Length > 0 ? endLine : null;
        }

        foreach (var block in blocks)
        {
            if (block.IsHeading)
            {
                if (sb.Length >= minChars && !carryOnly) Flush(carryOverlap: false);
                else if (carryOnly) { sb.Clear(); carryOnly = false; }
                heading = block.HeadingPath ?? block.Text;
                continue;
            }

            if (block.HeadingPath != heading && block.HeadingPath is not null)
            {
                if (sb.Length >= minChars) Flush(carryOverlap: false);
                heading = block.HeadingPath;
            }

            foreach (var piece in block.Text.Length > maxChars ? SplitLong(block.Text, maxChars) : new[] { block.Text })
            {
                if (sb.Length > 0 && !carryOnly && sb.Length + piece.Length + 1 > maxChars) Flush(carryOverlap: true);
                sb.Append(piece).Append('\n');
                carryOnly = false;
                if (block.Page is { } p) pages.Add(p);
                startLine ??= block.StartLine;
                if (block.EndLine is not null) endLine = block.EndLine;
            }
        }
        Flush(carryOverlap: false);
        return chunks;
    }

    public static int EstimateTokens(string text) => Math.Max(1, (int)Math.Ceiling(text.Length / 4.0));

    /// <summary>Split oversized text at sentence or line boundaries.</summary>
    internal static IEnumerable<string> SplitLong(string text, int maxChars)
    {
        var start = 0;
        while (start < text.Length)
        {
            var len = Math.Min(maxChars, text.Length - start);
            if (start + len < text.Length)
            {
                var window = text.AsSpan(start, len);
                var cut = Math.Max(window.LastIndexOf(". "), window.LastIndexOf('\n'));
                if (cut > maxChars / 2) len = cut + 1;
            }
            yield return text.Substring(start, len).Trim();
            start += len;
        }
    }

    internal static string Tail(string text, int chars)
    {
        if (chars <= 0 || text.Length <= chars) return chars <= 0 ? string.Empty : text;
        var tail = text[^chars..];
        var boundary = tail.IndexOfAny([' ', '\n']);
        return boundary > 0 && boundary < tail.Length - 1 ? tail[(boundary + 1)..] : tail;
    }
}
