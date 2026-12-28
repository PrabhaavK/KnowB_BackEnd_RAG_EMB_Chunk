using System.Globalization;
using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using KnowledgeBase.Application.Abstractions.Documents;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace KnowledgeBase.Infrastructure.Documents;

/// <summary>
/// Excel (.xlsx) extraction. Each sheet becomes a heading; rows are written as "Header: value" pairs and grouped
/// into blocks so each chunk keeps its column names (good for retrieval). Formulas are not evaluated; the cached
/// value saved by Excel is used. Macros, charts and images are ignored.
/// </summary>
public sealed partial class DocumentExtractor
{
    private const long MaxXlsxUncompressedBytes = 300L * 1024 * 1024;
    private const int MaxRowsPerSheet = 20_000;
    private const int RowsPerBlock = 15;
    private const int MaxCellChars = 2_000;

    private static List<TextBlock> ExtractXlsx(MemoryStream stream, List<string> warnings)
    {
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        {
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                total += entry.Length;
                if (total > MaxXlsxUncompressedBytes || (entry.CompressedLength > 0 && entry.Length / entry.CompressedLength > 200))
                    throw new UnsupportedDocumentException("archive_bomb", "The Excel workbook is abnormally compressed and was rejected.");
                if (entry.FullName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase))
                    warnings.Add("Embedded macros were ignored.");
            }
        }
        stream.Position = 0;

        var blocks = new List<TextBlock>();
        try
        {
            using var doc = SpreadsheetDocument.Open(stream, false);
            var wbPart = doc.WorkbookPart ?? throw new UnsupportedDocumentException("xlsx_empty", "The workbook has no sheets.");
            var shared = wbPart.SharedStringTablePart?.SharedStringTable?.Elements<S.SharedStringItem>().Select(i => i.InnerText).ToArray() ?? [];
            var dateStyles = DateStyleIndexes(wbPart);

            var sheets = wbPart.Workbook?.Sheets?.Elements<S.Sheet>().ToList() ?? [];
            foreach (var sheet in sheets)
            {
                var name = sheet.Name?.Value ?? "Sheet";
                if (sheet.Id?.Value is not { } relId || wbPart.GetPartById(relId) is not WorksheetPart wsPart) continue;

                var heading = $"Sheet: {name}";
                List<string>? headers = null;
                var buffer = new StringBuilder();
                int rowsInBuffer = 0, rowCount = 0, firstRow = 0, lastRow = 0;
                var truncated = false;

                void Flush()
                {
                    if (rowsInBuffer == 0) return;
                    blocks.Add(new TextBlock(buffer.ToString().TrimEnd(), HeadingPath: heading, StartLine: firstRow, EndLine: lastRow));
                    buffer.Clear();
                    rowsInBuffer = 0;
                }

                using var reader = OpenXmlReader.Create(wsPart);
                while (reader.Read())
                {
                    if (reader.ElementType != typeof(S.Row) || !reader.IsStartElement) continue;
                    var row = (S.Row)reader.LoadCurrentElement()!;
                    var values = RowValues(row, shared, dateStyles);
                    if (values.All(string.IsNullOrWhiteSpace)) continue;

                    var rowNo = (int)(row.RowIndex?.Value ?? 0);
                    if (headers is null)
                    {
                        // First non-empty row is the header row.
                        headers = values.Select((v, i) => string.IsNullOrWhiteSpace(v) ? ColumnName(i) : v.Trim()).ToList();
                        blocks.Add(new TextBlock($"{name}: columns are {string.Join(", ", headers)}.", HeadingPath: heading, IsHeading: true));
                        continue;
                    }

                    if (++rowCount > MaxRowsPerSheet) { truncated = true; break; }
                    if (rowsInBuffer == 0) firstRow = rowNo;
                    lastRow = rowNo;

                    var parts = new List<string>();
                    for (var i = 0; i < values.Count; i++)
                    {
                        if (string.IsNullOrWhiteSpace(values[i])) continue;
                        var h = i < headers.Count ? headers[i] : ColumnName(i);
                        parts.Add($"{h}: {values[i].Trim()}");
                    }
                    buffer.Append("Row ").Append(rowNo).Append(" — ").AppendLine(string.Join("; ", parts));
                    if (++rowsInBuffer >= RowsPerBlock) Flush();
                }
                Flush();
                if (truncated) warnings.Add($"Sheet '{name}' has more than {MaxRowsPerSheet:N0} rows; the rest were skipped.");
            }
        }
        catch (UnsupportedDocumentException) { throw; }
        catch (Exception)
        {
            throw new UnsupportedDocumentException("xlsx_unreadable", "The Excel workbook could not be read.");
        }
        return blocks;
    }

    private static List<string> RowValues(S.Row row, string[] shared, HashSet<uint> dateStyles)
    {
        var values = new List<string>();
        foreach (var cell in row.Elements<S.Cell>())
        {
            var index = cell.CellReference?.Value is { } r ? ColumnIndex(r) : values.Count;
            while (values.Count < index) values.Add(string.Empty);
            var text = CellText(cell, shared, dateStyles);
            if (text.Length > MaxCellChars) text = text[..MaxCellChars];
            if (values.Count == index) values.Add(text); else values[index] = text;
        }
        return values;
    }

    private static string CellText(S.Cell cell, string[] shared, HashSet<uint> dateStyles)
    {
        var raw = cell.CellValue?.Text;
        var type = cell.DataType?.Value;
        if (type == S.CellValues.InlineString) return cell.InlineString?.InnerText ?? string.Empty;
        if (raw is null) return string.Empty;
        if (type == S.CellValues.SharedString)
            return int.TryParse(raw, out var i) && i >= 0 && i < shared.Length ? shared[i] : string.Empty;
        if (type == S.CellValues.Boolean) return raw == "1" ? "TRUE" : "FALSE";
        if (type == S.CellValues.Error) return string.Empty;

        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            if (cell.StyleIndex?.Value is { } s && dateStyles.Contains(s) && number is > 0 and < 2958466)
            {
                var dt = DateTime.FromOADate(number);
                return dt.TimeOfDay == TimeSpan.Zero ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            }
            return number.ToString("0.##########", CultureInfo.InvariantCulture);
        }
        return raw;
    }

    /// <summary>Style indexes whose number format is a date (built-in 14–22, 45–47 or a custom format with d/m/y).</summary>
    private static HashSet<uint> DateStyleIndexes(WorkbookPart wb)
    {
        var result = new HashSet<uint>();
        var stylesheet = wb.WorkbookStylesPart?.Stylesheet;
        if (stylesheet?.CellFormats is null) return result;

        var customDates = new HashSet<uint>();
        foreach (var nf in stylesheet.NumberingFormats?.Elements<S.NumberingFormat>() ?? [])
        {
            var code = nf.FormatCode?.Value ?? string.Empty;
            var stripped = System.Text.RegularExpressions.Regex.Replace(code, "\"[^\"]*\"|\\[[^\\]]*\\]", string.Empty).ToLowerInvariant();
            if (stripped.Contains('y') || stripped.Contains('d') || (stripped.Contains('m') && !stripped.Contains('0')))
                customDates.Add(nf.NumberFormatId?.Value ?? 0);
        }

        uint index = 0;
        foreach (var cf in stylesheet.CellFormats.Elements<S.CellFormat>())
        {
            var id = cf.NumberFormatId?.Value ?? 0;
            if (id is >= 14 and <= 22 or >= 45 and <= 47 || customDates.Contains(id)) result.Add(index);
            index++;
        }
        return result;
    }

    private static int ColumnIndex(string cellReference)
    {
        var col = 0;
        foreach (var ch in cellReference)
        {
            if (!char.IsLetter(ch)) break;
            col = col * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        }
        return Math.Max(0, col - 1);
    }

    private static string ColumnName(int index)
    {
        var name = string.Empty;
        for (var n = index + 1; n > 0; n = (n - 1) / 26) name = (char)('A' + (n - 1) % 26) + name;
        return $"Column {name}";
    }
}
