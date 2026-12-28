using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using KnowledgeBase.Application.Abstractions.Documents;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace KnowledgeBase.Infrastructure.Documents;

/// <summary>
/// Validates by extension + file signature and dispatches to a local extractor. Never executes macros or code.
/// Scanned/empty documents are rejected instead of becoming empty "successful" documents.
/// </summary>
public sealed partial class DocumentExtractor : IDocumentExtractor
{
    public const string Version = "extract-v1";
    private const long MaxDocxUncompressedBytes = 200L * 1024 * 1024;
    private const int MaxExtractedChars = 5_000_000;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".md", ".markdown", ".csv", ".log", ".vtt", ".srt", ".json", ".rst", ".adoc" };

    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csproj", ".sln", ".slnx", ".ts", ".tsx", ".js", ".jsx", ".mjs", ".py", ".java", ".kt", ".go", ".rb", ".php",
        ".swift", ".c", ".h", ".cpp", ".hpp", ".sql", ".xml", ".yaml", ".yml", ".toml", ".ini", ".config", ".html", ".css",
        ".scss", ".sh", ".ps1", ".razor", ".cshtml", ".gradle", ".tf", ".dockerfile", ".proto", ".graphql"
    };

    public FileValidationResult Validate(string fileName, ReadOnlySpan<byte> header, long byteLength)
    {
        var ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        if (byteLength <= 0) throw new UnsupportedDocumentException("empty_file", "The file is empty.");

        switch (ext)
        {
            case ".pdf":
                if (!header.StartsWith("%PDF-"u8)) throw new UnsupportedDocumentException("bad_signature", "The file is not a valid PDF.");
                return new FileValidationResult("application/pdf", "pdf");
            case ".docx":
                if (!header.StartsWith("PK\u0003\u0004"u8)) throw new UnsupportedDocumentException("bad_signature", "The file is not a valid Word (.docx) document.");
                return new FileValidationResult("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "docx");
            case ".doc":
                throw new UnsupportedDocumentException("unsupported_type", "Legacy .doc files are not supported. Save as .docx and upload again.");
            case ".xlsx":
                if (!header.StartsWith("PK\u0003\u0004"u8)) throw new UnsupportedDocumentException("bad_signature", "The file is not a valid Excel (.xlsx) workbook.");
                return new FileValidationResult("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "xlsx");
            case ".xls":
            case ".xlsm":
            case ".xlsb":
                throw new UnsupportedDocumentException("unsupported_type", "Only .xlsx workbooks are supported. Save the file as .xlsx (without macros) and upload again.");
        }

        var isText = TextExtensions.Contains(ext);
        var isCode = CodeExtensions.Contains(ext) || Path.GetFileName(fileName ?? "").Equals("Dockerfile", StringComparison.OrdinalIgnoreCase);
        if (!isText && !isCode)
            throw new UnsupportedDocumentException("unsupported_type", $"Unsupported file type '{ext}'. Upload PDF, DOCX, XLSX, text, Markdown or source code.");
        if (header.IndexOf((byte)0) >= 0) throw new UnsupportedDocumentException("binary_content", "The file appears to be binary, not text.");
        if (byteLength > 10 * 1024 * 1024) throw new UnsupportedDocumentException("too_large", "Text and code files are limited to 10 MB.");
        var mime = ext switch { ".md" or ".markdown" => "text/markdown", ".json" => "application/json", ".csv" => "text/csv", _ => "text/plain" };
        return new FileValidationResult(mime, isCode && !isText ? "code" : "text");
    }

    public async Task<ExtractedDocument> ExtractAsync(Stream content, string fileName, string mimeType, CancellationToken ct)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        await using var ms = new MemoryStream();
        await content.CopyToAsync(ms, ct);
        ms.Position = 0;

        var warnings = new List<string>();
        IReadOnlyList<TextBlock> blocks = ext switch
        {
            ".pdf" => ExtractPdf(ms, warnings),
            ".docx" => ExtractDocx(ms, warnings),
            ".xlsx" => ExtractXlsx(ms, warnings),
            _ when CodeExtensions.Contains(ext) || fileName.EndsWith("Dockerfile", StringComparison.OrdinalIgnoreCase) => ExtractCode(ReadText(ms), Path.GetFileName(fileName)),
            ".vtt" or ".srt" => ExtractPlain(StripSubtitleTimings(ReadText(ms)), markdown: false),
            ".md" or ".markdown" => ExtractPlain(ReadText(ms), markdown: true),
            _ => ExtractPlain(ReadText(ms), markdown: false)
        };

        var normalized = blocks.Select(b => b with { Text = TextNormalizer.Normalize(b.Text) }).Where(b => b.Text.Length > 0).ToList();
        var total = normalized.Sum(b => b.Text.Length);
        if (total < 20)
            throw new UnsupportedDocumentException("empty_extraction",
                "No readable text was found. Scanned PDFs and image-only documents need OCR before upload.");
        if (total > MaxExtractedChars)
            throw new UnsupportedDocumentException("too_much_text", "The document contains more text than the ingestion limit allows.");
        return new ExtractedDocument(Version, normalized, warnings);
    }

    // ───────────── PDF (PdfPig) ─────────────

    private static List<TextBlock> ExtractPdf(Stream stream, List<string> warnings)
    {
        var blocks = new List<TextBlock>();
        try
        {
            using var pdf = PdfDocument.Open(stream);
            var emptyPages = 0;
            foreach (var page in pdf.GetPages())
            {
                var text = ContentOrderTextExtractor.GetText(page);
                if (string.IsNullOrWhiteSpace(text)) { emptyPages++; continue; }
                foreach (var para in SplitParagraphs(text))
                    blocks.Add(new TextBlock(para, Page: page.Number));
            }
            if (emptyPages > 0) warnings.Add($"{emptyPages} page(s) had no extractable text (possibly scanned images).");
        }
        catch (UnsupportedDocumentException) { throw; }
        catch (Exception ex) when (ex.GetType().Name.Contains("Encrypt", StringComparison.OrdinalIgnoreCase))
        {
            throw new UnsupportedDocumentException("encrypted", "Password-protected PDFs are not supported.");
        }
        catch (Exception)
        {
            throw new UnsupportedDocumentException("pdf_unreadable", "The PDF could not be read. It may be corrupted or encrypted.");
        }
        return blocks;
    }

    // ───────────── DOCX (Open XML SDK) ─────────────

    private static List<TextBlock> ExtractDocx(MemoryStream stream, List<string> warnings)
    {
        // Archive-bomb guard before parsing.
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        {
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                total += entry.Length;
                if (total > MaxDocxUncompressedBytes || (entry.CompressedLength > 0 && entry.Length / entry.CompressedLength > 200))
                    throw new UnsupportedDocumentException("archive_bomb", "The Word document is abnormally compressed and was rejected.");
                if (entry.FullName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase))
                    warnings.Add("Embedded macros were ignored.");
            }
        }
        stream.Position = 0;

        var blocks = new List<TextBlock>();
        try
        {
            using var doc = WordprocessingDocument.Open(stream, false);
            var body = doc.MainDocumentPart?.Document?.Body
                       ?? throw new UnsupportedDocumentException("docx_empty", "The Word document has no body.");
            var headings = new List<(int Level, string Text)>();
            foreach (var element in body.Elements())
            {
                if (element is Paragraph p)
                {
                    var text = p.InnerText?.Trim() ?? string.Empty;
                    if (text.Length == 0) continue;
                    var style = p.ParagraphProperties?.ParagraphStyleId?.Val?.Value ?? string.Empty;
                    var level = HeadingLevel(style);
                    if (level > 0)
                    {
                        headings.RemoveAll(h => h.Level >= level);
                        headings.Add((level, text));
                        blocks.Add(new TextBlock(text, HeadingPath: Path(headings), IsHeading: true));
                    }
                    else
                    {
                        var isListItem = p.ParagraphProperties?.NumberingProperties is not null;
                        blocks.Add(new TextBlock(isListItem ? "• " + text : text, HeadingPath: Path(headings)));
                    }
                }
                else if (element is Table table)
                {
                    var sb = new StringBuilder();
                    foreach (var row in table.Elements<TableRow>())
                        sb.AppendLine(string.Join(" | ", row.Elements<TableCell>().Select(c => c.InnerText.Trim())));
                    if (sb.Length > 0) blocks.Add(new TextBlock(sb.ToString().TrimEnd(), HeadingPath: Path(headings)));
                }
            }
        }
        catch (UnsupportedDocumentException) { throw; }
        catch (Exception)
        {
            throw new UnsupportedDocumentException("docx_unreadable", "The Word document could not be read.");
        }
        return blocks;

        static string? Path(List<(int Level, string Text)> h) => h.Count == 0 ? null : string.Join(" > ", h.Select(x => x.Text));
    }

    private static int HeadingLevel(string styleId)
    {
        if (styleId.Equals("Title", StringComparison.OrdinalIgnoreCase)) return 1;
        if (styleId.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) && int.TryParse(styleId["Heading".Length..], out var n)) return Math.Clamp(n, 1, 9);
        return 0;
    }

    // ───────────── Text / Markdown / Code ─────────────

    private static string ReadText(MemoryStream ms)
    {
        var bytes = ms.ToArray();
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿'); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }

    private static List<TextBlock> ExtractPlain(string text, bool markdown)
    {
        var blocks = new List<TextBlock>();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var headings = new List<(int Level, string Text)>();
        var buffer = new StringBuilder();
        var start = 1;
        var inFence = false;

        void Flush(int endLine)
        {
            if (buffer.Length > 0)
                blocks.Add(new TextBlock(buffer.ToString().TrimEnd(), HeadingPath: HeadingPath(), StartLine: start, EndLine: endLine));
            buffer.Clear();
        }
        string? HeadingPath() => headings.Count == 0 ? null : string.Join(" > ", headings.Select(h => h.Text));

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var lineNo = i + 1;
            if (markdown && line.TrimStart().StartsWith("```")) inFence = !inFence;

            if (markdown && !inFence && HeadingRegex().Match(line) is { Success: true } m)
            {
                Flush(lineNo - 1);
                var level = m.Groups[1].Value.Length;
                headings.RemoveAll(h => h.Level >= level);
                headings.Add((level, m.Groups[2].Value.Trim()));
                blocks.Add(new TextBlock(m.Groups[2].Value.Trim(), HeadingPath: HeadingPath(), StartLine: lineNo, EndLine: lineNo, IsHeading: true));
                start = lineNo + 1;
                continue;
            }
            if (!inFence && string.IsNullOrWhiteSpace(line))
            {
                Flush(lineNo - 1);
                start = lineNo + 1;
                continue;
            }
            if (buffer.Length == 0) start = lineNo;
            buffer.AppendLine(line);
        }
        Flush(lines.Length);
        return blocks;
    }

    private static List<TextBlock> ExtractCode(string text, string fileName)
    {
        const int linesPerBlock = 60;
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var blocks = new List<TextBlock>();
        for (var i = 0; i < lines.Length; i += linesPerBlock)
        {
            var slice = lines.Skip(i).Take(linesPerBlock).ToArray();
            var body = string.Join('\n', slice).TrimEnd();
            if (body.Trim().Length == 0) continue;
            blocks.Add(new TextBlock($"```{Path.GetExtension(fileName).TrimStart('.')}\n{body}\n```", HeadingPath: fileName,
                StartLine: i + 1, EndLine: i + slice.Length));
        }
        return blocks;
    }

    private static IEnumerable<string> SplitParagraphs(string text) =>
        Regex.Split(text.Replace("\r\n", "\n"), @"\n\s*\n").Select(p => p.Trim()).Where(p => p.Length > 0);

    private static string StripSubtitleTimings(string text) =>
        string.Join('\n', text.Replace("\r\n", "\n").Split('\n')
            .Where(l => !SubtitleTiming().IsMatch(l) && !Regex.IsMatch(l.Trim(), @"^\d+$") && !l.StartsWith("WEBVTT")));

    [GeneratedRegex(@"^(#{1,6})\s+(.+)$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^\s*\d{1,2}:\d{2}(:\d{2})?[.,]\d{3}\s+-->\s+")]
    private static partial Regex SubtitleTiming();
}

/// <summary>Whitespace clean-up that preserves code indentation and table pipes.</summary>
public static partial class TextNormalizer
{
    public static string Normalize(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var t = text.Replace("\r\n", "\n").Replace(' ', ' ').Replace("​", string.Empty);
        if (t.Contains("```")) return t.Trim();
        t = MultiSpace().Replace(t, " ");
        t = MultiNewline().Replace(t, "\n\n");
        return t.Trim();
    }

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex MultiSpace();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex MultiNewline();
}
