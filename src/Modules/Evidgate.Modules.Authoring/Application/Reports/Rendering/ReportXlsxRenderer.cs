using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using Evidgate.Modules.Authoring.Application.Import.Formats;

namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// Renders a report document as an XLSX workbook: one sheet per section, titled by the section's title. Every text
/// goes through the flat export's neutralisation, so a formula or markup in the snapshot stays text in the cell.
/// </summary>
internal static class ReportXlsxRenderer
{
    private const int MaxRows = 1_048_576;
    private const int MaxCellLength = 32_767;
    private const int MaxSheetNameLength = 31;

    // Widths are in characters of the default font. The first column holds names, labels and identifiers.
    private const string FirstColumnWidth = "40";
    private const string OtherColumnWidth = "24";

    /// <summary>The index of the wrapped, top-aligned format in <see cref="StyleSheet"/>.</summary>
    private const string WrappedStyle = "1";

    // Fixed text, so the workbook stays byte-stable. The second cell format is the only one the cells use.
    private const string StyleSheet =
        "<fonts count=\"1\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>"
        + "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill>"
        + "<fill><patternFill patternType=\"gray125\"/></fill></fills>"
        + "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>"
        + "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>"
        + "<cellXfs count=\"2\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>"
        + "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyAlignment=\"1\">"
        + "<alignment vertical=\"top\" wrapText=\"1\"/></xf></cellXfs>"
        + "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>";

    /// <summary>Writes the workbook into <paramref name="output"/>, which stays open for the caller.</summary>
    /// <param name="document">The report to render.</param>
    /// <param name="output">The destination; it is not disposed.</param>
    /// <param name="cancellationToken">Checked before the package is started and between rows.</param>
    /// <exception cref="ReportRenderException">A section exceeds the workbook's row or cell limits.</exception>
    internal static void Render(ReportDocument document, Stream output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var section in document.Sections)
        {
            RefuseIfTooManyRows(section);
        }

        var names = SheetNames(document.Sections);
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        SpreadsheetPackage.WriteWorkbookParts(archive, names, WriteStyles);
        for (var index = 0; index < document.Sections.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var section = document.Sections[index];
            var entry = OoxmlPackage.CreateEntry(archive, SpreadsheetPackage.WorksheetPartName(index + 1));
            using var part = entry.Open();
            OoxmlPackage.WriteDocument(part, writer => SpreadsheetCells.WriteSheetData(
                writer, () => WriteSection(writer, section, cancellationToken), () => WriteColumns(writer, section)));
        }
    }

    private static void WriteStyles(XmlWriter writer)
    {
        writer.WriteStartElement("styleSheet", XlsxFormat.MainNamespace);
        writer.WriteRaw(StyleSheet);
        writer.WriteEndElement();
    }

    /// <summary>Gives every column the section uses a fixed width, so wrapped text stays readable.</summary>
    private static void WriteColumns(XmlWriter writer, ReportDocumentSection section)
    {
        var columns = section.Blocks.OfType<ReportTable>()
            .Select(table => table.Columns.Count > 0 ? table.Columns.Count : table.Rows.Select(row => row.Count).DefaultIfEmpty().Max())
            .DefaultIfEmpty()
            .Max();
        writer.WriteStartElement("cols", XlsxFormat.MainNamespace);
        WriteColumnWidth(writer, 1, 1, FirstColumnWidth);
        if (columns > 1)
        {
            WriteColumnWidth(writer, 2, columns, OtherColumnWidth);
        }

        writer.WriteEndElement();
    }

    private static void WriteColumnWidth(XmlWriter writer, int first, int last, string width)
    {
        writer.WriteStartElement("col", XlsxFormat.MainNamespace);
        writer.WriteAttributeString("min", first.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("max", last.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("width", width);
        writer.WriteAttributeString("customWidth", "1");
        writer.WriteEndElement();
    }

    /// <summary>Counts a section's rows from the lists' lengths, so an oversized table is refused before any row is read.</summary>
    private static void RefuseIfTooManyRows(ReportDocumentSection section)
    {
        long rows = 1;
        foreach (var block in section.Blocks)
        {
            rows += 1 + BlockRows(block);
        }

        if (rows > MaxRows)
        {
            throw new ReportRenderException("render_too_large", "A report section exceeds the workbook row limit.");
        }
    }

    private static long BlockRows(ReportBlock block) => block switch
    {
        ReportTable table => (table.Columns.Count > 0 ? 1 : 0) + table.Rows.Count,
        _ => 1,
    };

    private static void WriteSection(XmlWriter writer, ReportDocumentSection section, CancellationToken cancellationToken)
    {
        var row = WriteCells(writer, 1, [section.Title]);
        foreach (var block in section.Blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SpreadsheetCells.WriteRowStart(writer, row++);
            writer.WriteEndElement();
            row = WriteBlock(writer, block, row, cancellationToken);
        }
    }

    private static int WriteBlock(XmlWriter writer, ReportBlock block, int row, CancellationToken cancellationToken) =>
        block switch
        {
            ReportHeading heading => WriteCells(writer, row, [heading.Text]),
            ReportParagraph paragraph => WriteCells(writer, row, [paragraph.Text]),
            ReportTable table => WriteTable(writer, table, row, cancellationToken),
            _ => throw new InvalidOperationException($"Unknown report block {block.GetType().Name}."),
        };

    private static int WriteTable(XmlWriter writer, ReportTable table, int row, CancellationToken cancellationToken)
    {
        if (table.Columns.Count > 0)
        {
            row = WriteCells(writer, row, table.Columns);
        }

        foreach (var cells in table.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            row = WriteCells(writer, row, cells);
        }

        return row;
    }

    /// <summary>Writes one row of text cells starting at column A and returns the next row number.</summary>
    private static int WriteCells(XmlWriter writer, int row, IReadOnlyList<string> cells)
    {
        SpreadsheetCells.WriteRowStart(writer, row);
        for (var column = 0; column < cells.Count; column++)
        {
            var carried = CarriedWithinLimit(cells[column]);
            SpreadsheetCells.WriteCarriedTextCell(writer, SpreadsheetCells.Reference(column + 1, row), carried, WrappedStyle);
        }

        writer.WriteEndElement();
        return row + 1;
    }

    /// <summary>Neutralises a cell's text and refuses, never truncates, a value Excel cannot store.</summary>
    private static string CarriedWithinLimit(string value)
    {
        var carried = OoxmlPackage.CarriedValue(value);
        if (carried.Length > MaxCellLength)
        {
            throw new ReportRenderException("render_too_large", "A report cell exceeds the workbook cell limit.");
        }

        return carried;
    }

    /// <summary>
    /// Gives every section a sheet name Excel accepts and that no earlier sheet already uses, falling back to the
    /// section's position when the title cannot be used.
    /// </summary>
    private static List<string> SheetNames(IReadOnlyList<ReportDocumentSection> sections)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>(sections.Count);
        for (var index = 0; index < sections.Count; index++)
        {
            var name = SafeSheetName(sections[index].Title);
            if (name.Length == 0 || !taken.Add(name))
            {
                name = UniqueFallback(index, taken);
            }

            names.Add(name);
        }

        return names;
    }

    private static string UniqueFallback(int index, HashSet<string> taken)
    {
        var candidate = $"section_{index}";
        for (var suffix = 2; taken.Contains(candidate); suffix++)
        {
            candidate = $"section_{index}_{suffix}";
        }

        taken.Add(candidate);
        return candidate;
    }

    /// <summary>Removes the characters Excel forbids in sheet names and truncates to its length limit.</summary>
    private static string SafeSheetName(string title)
    {
        var builder = new StringBuilder(title.Length);
        foreach (var character in title)
        {
            if (character is '[' or ']' or ':' or '*' or '?' or '/' or '\\' || char.IsControl(character))
            {
                continue;
            }

            builder.Append(character);
        }

        var length = Math.Min(builder.Length, MaxSheetNameLength);
        if (length > 0 && char.IsHighSurrogate(builder[length - 1]))
        {
            length--;
        }

        return builder.ToString(0, length).Trim('\'');
    }
}
