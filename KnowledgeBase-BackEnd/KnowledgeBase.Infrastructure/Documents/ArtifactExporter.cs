using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using KnowledgeBase.Application.Abstractions.Documents;

namespace KnowledgeBase.Infrastructure.Documents;

/// <summary>
/// Exports approved artifacts to editable Word or Markdown. Generated Markdown is treated as untrusted text:
/// it is rendered as plain runs (no HTML, fields or hyperlinks are injected).
/// </summary>
public sealed partial class ArtifactExporter : IArtifactExporter
{
    public byte[] ToMarkdown(string title, string markdown, string footer) =>
        Encoding.UTF8.GetBytes($"# {title}\n\n{markdown.Trim()}\n\n---\n\n{footer.Trim()}\n");

    public byte[] ToDocx(string title, string markdown, string footer)
    {
        using var ms = new MemoryStream();
        using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var body = new Body();
            main.Document = new Document(body);

            body.Append(Para(title, bold: true, size: 36));
            var inCode = false;
            foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.TrimEnd();
                if (line.TrimStart().StartsWith("```")) { inCode = !inCode; continue; }
                if (inCode) { body.Append(Para(line, mono: true, size: 18)); continue; }
                if (line.Length == 0) { body.Append(new Paragraph()); continue; }

                var h = HeadingRegex().Match(line);
                if (h.Success)
                {
                    var level = h.Groups[1].Value.Length;
                    body.Append(Para(Clean(h.Groups[2].Value), bold: true, size: level switch { 1 => 32, 2 => 28, 3 => 24, _ => 22 }));
                    continue;
                }
                var bullet = BulletRegex().Match(line);
                if (bullet.Success)
                {
                    body.Append(Para("• " + Clean(bullet.Groups[2].Value), indent: 360 + 360 * Math.Min(3, bullet.Groups[1].Value.Length / 2)));
                    continue;
                }
                var numbered = NumberedRegex().Match(line);
                if (numbered.Success)
                {
                    body.Append(Para($"{numbered.Groups[1].Value}. {Clean(numbered.Groups[2].Value)}", indent: 360));
                    continue;
                }
                body.Append(Para(Clean(line)));
            }

            body.Append(new Paragraph());
            foreach (var line in footer.Replace("\r\n", "\n").Split('\n'))
                body.Append(Para(line, size: 18, italic: true));

            body.Append(new SectionProperties(new PageMargin { Top = 1080, Bottom = 1080, Left = 1080U, Right = 1080U, Header = 720U, Footer = 720U, Gutter = 0U }));
            main.Document.Save();
        }
        return ms.ToArray();
    }

    private static Paragraph Para(string text, bool bold = false, bool italic = false, bool mono = false, int size = 22, int indent = 0)
    {
        var props = new RunProperties();
        if (bold) props.Append(new Bold());
        if (italic) props.Append(new Italic());
        if (mono) props.Append(new RunFonts { Ascii = "Consolas", HighAnsi = "Consolas" });
        props.Append(new FontSize { Val = size.ToString() });

        var run = new Run(props, new Text(text) { Space = SpaceProcessingModeValues.Preserve });
        var paragraph = new Paragraph(run);
        if (indent > 0) paragraph.PrependChild(new ParagraphProperties(new Indentation { Left = indent.ToString() }));
        return paragraph;
    }

    /// <summary>Strip inline Markdown emphasis/code markers; keep citation markers like [1].</summary>
    private static string Clean(string s) => InlineMarkup().Replace(s, "$2");

    [GeneratedRegex(@"^(#{1,6})\s+(.*)$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^(\s*)[-*+]\s+(.*)$")]
    private static partial Regex BulletRegex();

    [GeneratedRegex(@"^\s*(\d+)[.)]\s+(.*)$")]
    private static partial Regex NumberedRegex();

    [GeneratedRegex(@"(\*\*|__|\*|_|`)(.+?)\1")]
    private static partial Regex InlineMarkup();
}
