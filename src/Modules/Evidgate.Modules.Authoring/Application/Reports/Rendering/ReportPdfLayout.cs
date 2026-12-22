using System.Text;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;

namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// Builds the MigraDoc model of one report. Every string goes through <c>AddText</c>, never through formatted markup,
/// so a <c>&lt;b&gt;</c> or <c>&amp;</c> in the snapshot prints exactly as typed.
/// </summary>
internal static class ReportPdfLayout
{
    private const double UsableWidthCm = 17;
    private const double CellPaddingPoints = 7;

    // Far below a page of 9 point lines, so a row of this height always fits under the repeated header row.
    private const int MaxRowLines = 40;

    internal static Document Build(ReportDocument report, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var document = new Document();
        document.Info.Title = "Test case report";
        DefineStyles(document);

        var section = document.AddSection();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.LeftMargin = Unit.FromCentimeter(2);
        section.PageSetup.RightMargin = Unit.FromCentimeter(2);
        section.PageSetup.TopMargin = Unit.FromCentimeter(2);
        section.PageSetup.BottomMargin = Unit.FromCentimeter(2);

        foreach (var reportSection in report.Sections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddSection(section, reportSection, cancellationToken);
        }
        return document;
    }

    /// <summary>Strips characters XML and PDF text cannot carry; keeps line feeds and all valid text.</summary>
    internal static string Clean(string text)
    {
        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var character = text[i];
            if (char.IsHighSurrogate(character) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                builder.Append(character).Append(text[++i]);
            }
            else if (char.IsSurrogate(character) || character is '\uFFFE' or '\uFFFF')
            {
                builder.Append('\uFFFD');
            }
            else if (character == '\r')
            {
                continue;
            }
            else
            {
                builder.Append(character == '\n' || character >= ' ' ? character : ' ');
            }
        }
        return builder.ToString();
    }

    private static void DefineStyles(Document document)
    {
        var normal = document.Styles["Normal"]!;
        normal.Font.Name = ReportPdfFonts.FamilyName;
        normal.Font.Size = Unit.FromPoint(10);
        normal.ParagraphFormat.SpaceAfter = Unit.FromPoint(3);

        var sectionHeading = document.Styles.AddStyle("SectionHeading", "Normal");
        sectionHeading.Font.Size = Unit.FromPoint(16);
        sectionHeading.Font.Bold = true;
        sectionHeading.ParagraphFormat.SpaceBefore = Unit.FromPoint(12);
        sectionHeading.ParagraphFormat.SpaceAfter = Unit.FromPoint(6);
        sectionHeading.ParagraphFormat.KeepWithNext = true;

        var blockHeading = document.Styles.AddStyle("BlockHeading", "Normal");
        blockHeading.Font.Size = Unit.FromPoint(12);
        blockHeading.Font.Bold = true;
        blockHeading.ParagraphFormat.SpaceBefore = Unit.FromPoint(8);
        blockHeading.ParagraphFormat.KeepWithNext = true;

        var tableCell = document.Styles.AddStyle("TableCell", "Normal");
        tableCell.Font.Size = Unit.FromPoint(9);
        tableCell.ParagraphFormat.SpaceAfter = Unit.FromPoint(0);

        var tableHeader = document.Styles.AddStyle("TableHeader", "TableCell");
        tableHeader.Font.Bold = true;
    }

    private static void AddSection(Section page, ReportDocumentSection section, CancellationToken cancellationToken)
    {
        AddStyledText(page.AddParagraph(), section.Title, "SectionHeading", fontSize: 16);
        foreach (var block in section.Blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (block)
            {
                case ReportHeading heading:
                    AddStyledText(page.AddParagraph(), heading.Text, "BlockHeading", fontSize: 12);
                    break;
                case ReportParagraph paragraph:
                    AddStyledText(page.AddParagraph(), paragraph.Text, "Normal", fontSize: 10);
                    break;
                case ReportTable table:
                    AddTable(page, table, cancellationToken);
                    break;
                default:
                    throw new ReportRenderException("malformed_payload", "The report contains an unknown block kind.");
            }
        }
    }

    private static void AddTable(Section page, ReportTable table, CancellationToken cancellationToken)
    {
        var columnCount = table.Columns.Count > 0
            ? table.Columns.Count
            : table.Rows.Select(row => row.Count).DefaultIfEmpty(0).Max();
        if (table.Rows.Any(row => row.Count != columnCount))
        {
            throw new ReportRenderException("malformed_payload", "A table row does not match its column count.");
        }
        if (columnCount == 0)
        {
            return;
        }

        var layout = page.AddTable();
        layout.Borders.Width = Unit.FromPoint(0.5);
        var columnWidth = Unit.FromCentimeter(UsableWidthCm / columnCount);
        for (var column = 0; column < columnCount; column++)
        {
            layout.AddColumn(columnWidth);
        }
        var lineWidth = ReportPdfWrap.CharactersPerLine(columnWidth.Point - CellPaddingPoints, fontSize: 9);
        if (table.Columns.Count > 0)
        {
            AddRow(layout, table.Columns, "TableHeader", headingFormat: true, lineWidth);
        }
        foreach (var row in table.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddRow(layout, row, "TableCell", headingFormat: false, lineWidth);
        }
    }

    // A row never splits across pages and a taller one is clipped, so long cells continue in further rows.
    private static void AddRow(Table layout, IReadOnlyList<string> cells, string styleName, bool headingFormat, int lineWidth)
    {
        var parts = cells
            .Select(cell => ReportPdfWrap.Lines(Clean(cell), lineWidth).Chunk(MaxRowLines).ToArray())
            .ToArray();
        var rows = parts.Max(part => part.Length);
        for (var index = 0; index < rows; index++)
        {
            var row = layout.AddRow();
            row.HeadingFormat = headingFormat;
            for (var column = 0; column < parts.Length; column++)
            {
                var lines = index < parts[column].Length ? parts[column][index] : [];
                AddLines(row.Cells[column].AddParagraph(), lines, styleName);
            }
        }
    }

    private static void AddStyledText(Paragraph paragraph, string text, string styleName, double fontSize)
    {
        var lineWidth = ReportPdfWrap.CharactersPerLine(Unit.FromCentimeter(UsableWidthCm).Point, fontSize);
        AddLines(paragraph, ReportPdfWrap.Lines(Clean(text), lineWidth), styleName);
    }

    private static void AddLines(Paragraph paragraph, IReadOnlyList<string> lines, string styleName)
    {
        paragraph.Style = styleName;
        for (var line = 0; line < lines.Count; line++)
        {
            if (line > 0)
            {
                paragraph.AddLineBreak();
            }
            paragraph.AddText(lines[line]);
        }
    }
}
