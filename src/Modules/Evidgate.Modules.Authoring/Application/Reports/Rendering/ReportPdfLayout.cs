using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;

namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// Builds the MigraDoc model of one report and measures its limits before layout. Every string goes through
/// <see cref="ReportPdfText.Prepare"/>, never through formatted markup, so a <c>&lt;b&gt;</c> or <c>&amp;</c> in the
/// snapshot prints exactly as typed.
/// </summary>
internal static class ReportPdfLayout
{
    private const double UsableWidthCm = 17;
    private const double CellPaddingPoints = 7;

    // Far below a page of 9 point lines, so a row of this height always fits under the repeated header row.
    private const int MaxRowLines = 40;

    private const double TitleFontSize = 16;
    private const double HeadingFontSize = 12;
    private const double ParagraphFontSize = 10;
    private const double CellFontSize = 9;

    /// <summary>
    /// Measures rows, characters and physical lines before any layout starts; returns true when any text needed a
    /// code-point marker (so the document carries its explanatory line). Refuses over-budget reports with the typed
    /// PDF limit that names the limit.
    /// </summary>
    internal static bool Measure(ReportDocument report, CancellationToken cancellationToken)
    {
        var measurement = new Measurement(report.Language, cancellationToken);
        measurement.Visit(report);
        return measurement.UsedMarker;
    }

    // Measures one report in one pass over the blocks; every limit is refused as soon as it is crossed, so an
    // oversized report never reaches layout and never builds MigraDoc rows.
    private sealed class Measurement(string language, CancellationToken cancellationToken)
    {
        internal long Rows { get; private set; }

        internal long Characters { get; private set; }

        internal long Lines { get; private set; }

        internal bool UsedMarker { get; private set; }

        internal void Visit(ReportDocument report)
        {
            foreach (var section in report.Sections)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Text(section.Title, WidthForText(TitleFontSize, bold: true));
                foreach (var block in section.Blocks)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Visit(block);
                }
            }

            if (UsedMarker)
            {
                Lines += ReportPdfWrap.CountLines(ReportPdfText.MarkerNotice(language), WidthForText(ParagraphFontSize));
                RefuseLines(Lines);
            }
        }

        private void Visit(ReportBlock block)
        {
            switch (block)
            {
                case ReportHeading heading:
                    CountRow();
                    Text(heading.Text, WidthForText(HeadingFontSize, bold: true));
                    break;
                case ReportParagraph paragraph:
                    CountRow();
                    Text(paragraph.Text, WidthForText(ParagraphFontSize));
                    break;
                case ReportTable table:
                    Table(table);
                    break;
                default:
                    throw new ReportRenderException("malformed_payload", "The report contains an unknown block kind.");
            }
        }

        private void Table(ReportTable table)
        {
            var columnCount = ValidateColumns(table);
            foreach (var _ in table.Rows)
            {
                CountRow();
            }

            if (columnCount == 0)
            {
                return;
            }

            var headerWidth = WidthForColumn(columnCount, bold: true);
            var bodyWidth = WidthForColumn(columnCount, bold: false);
            if (table.Columns.Count > 0)
            {
                CountRow();
                Cells(table.Columns, headerWidth);
            }

            foreach (var row in table.Rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Cells(row, bodyWidth);
            }
        }

        private void Cells(IReadOnlyList<string> cells, WrapWidth width)
        {
            var rowLines = 0;
            foreach (var cell in cells)
            {
                var text = ReportPdfText.Prepare(cell, out var marker, RemainingCharacters);
                UsedMarker |= marker;
                Characters += text.Length;
                RefuseCharacters(Characters);
                rowLines = Math.Max(rowLines, ReportPdfWrap.CountLines(text, width));
            }

            Lines += rowLines;
            RefuseLines(Lines);
        }

        private void Text(string raw, WrapWidth width)
        {
            var text = ReportPdfText.Prepare(raw, out var marker, RemainingCharacters);
            UsedMarker |= marker;
            Characters += text.Length;
            RefuseCharacters(Characters);
            Lines += ReportPdfWrap.CountLines(text, width);
            RefuseLines(Lines);
        }

        // Once the remaining character budget is crossed the very next lines refuse the report, so preparing more
        // of a huge string only to throw it away is wasted memory and time.
        private int RemainingCharacters => (int)Math.Clamp(
            ReportPdfRenderer.DefaultMaxCharacters - Characters, 0, ReportPdfRenderer.DefaultMaxCharacters);

        private void CountRow()
        {
            Rows++;
            RefuseRows(Rows);
        }
    }

    internal static Document Build(ReportDocument report, bool markerNotice, CancellationToken cancellationToken)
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

        if (markerNotice)
        {
            AddStyledText(
                section.AddParagraph(),
                ReportPdfText.MarkerNotice(report.Language),
                "Normal",
                ParagraphFontSize,
                bold: false);
        }

        foreach (var reportSection in report.Sections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddSection(section, reportSection, cancellationToken);
        }
        return document;
    }

    private static void RefuseRows(long rows)
    {
        if (rows > ReportPdfRenderer.DefaultMaxRows)
        {
            throw new ReportPdfLimitException(
                "pdf_rows",
                ReportPdfRenderer.DefaultMaxRows,
                rows,
                $"the report needs more than {ReportPdfRenderer.DefaultMaxRows} rows, over the PDF limit; download it as XLSX or DOCX instead");
        }
    }

    private static void RefuseCharacters(long characters)
    {
        if (characters > ReportPdfRenderer.DefaultMaxCharacters)
        {
            throw new ReportPdfLimitException(
                "pdf_characters",
                ReportPdfRenderer.DefaultMaxCharacters,
                characters,
                $"the report carries more than {ReportPdfRenderer.DefaultMaxCharacters} characters, over the PDF limit; download it as XLSX or DOCX instead");
        }
    }

    private static void RefuseLines(long lines)
    {
        if (lines > ReportPdfRenderer.DefaultMaxLines)
        {
            throw new ReportPdfLimitException(
                "pdf_lines",
                ReportPdfRenderer.DefaultMaxLines,
                lines,
                $"the report needs more than {ReportPdfRenderer.DefaultMaxLines} lines, over the PDF limit; download it as XLSX or DOCX instead");
        }
    }

    // The column count of a table, refused when a row does not match the headers (or the widest row).
    private static int ValidateColumns(ReportTable table)
    {
        var columnCount = table.Columns.Count > 0
            ? table.Columns.Count
            : table.Rows.Select(row => row.Count).DefaultIfEmpty(0).Max();
        if (table.Rows.Any(row => row.Count != columnCount))
        {
            throw new ReportRenderException("malformed_payload", "A table row does not match its column count.");
        }

        return columnCount;
    }

    private static WrapWidth WidthForText(double fontSize, bool bold = false) =>
        ReportPdfWrap.WidthFor(Unit.FromCentimeter(UsableWidthCm).Point, fontSize, bold);

    private static Unit ColumnWidth(int columnCount) => Unit.FromCentimeter(UsableWidthCm / columnCount);

    private static WrapWidth WidthForColumn(int columnCount, bool bold) =>
        ReportPdfWrap.WidthFor(ColumnWidth(columnCount).Point - CellPaddingPoints, CellFontSize, bold);

    private static void DefineStyles(Document document)
    {
        var normal = document.Styles["Normal"]!;
        normal.Font.Name = ReportPdfFonts.FamilyName;
        normal.Font.Size = Unit.FromPoint(ParagraphFontSize);
        normal.ParagraphFormat.SpaceAfter = Unit.FromPoint(3);

        var sectionHeading = document.Styles.AddStyle("SectionHeading", "Normal");
        sectionHeading.Font.Size = Unit.FromPoint(TitleFontSize);
        sectionHeading.Font.Bold = true;
        sectionHeading.ParagraphFormat.SpaceBefore = Unit.FromPoint(12);
        sectionHeading.ParagraphFormat.SpaceAfter = Unit.FromPoint(6);
        sectionHeading.ParagraphFormat.KeepWithNext = true;

        var blockHeading = document.Styles.AddStyle("BlockHeading", "Normal");
        blockHeading.Font.Size = Unit.FromPoint(HeadingFontSize);
        blockHeading.Font.Bold = true;
        blockHeading.ParagraphFormat.SpaceBefore = Unit.FromPoint(8);
        blockHeading.ParagraphFormat.KeepWithNext = true;

        var tableCell = document.Styles.AddStyle("TableCell", "Normal");
        tableCell.Font.Size = Unit.FromPoint(CellFontSize);
        tableCell.ParagraphFormat.SpaceAfter = Unit.FromPoint(0);

        var tableHeader = document.Styles.AddStyle("TableHeader", "TableCell");
        tableHeader.Font.Bold = true;
    }

    private static void AddSection(Section page, ReportDocumentSection section, CancellationToken cancellationToken)
    {
        AddStyledText(page.AddParagraph(), section.Title, "SectionHeading", TitleFontSize, bold: true);
        foreach (var block in section.Blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (block)
            {
                case ReportHeading heading:
                    AddStyledText(page.AddParagraph(), heading.Text, "BlockHeading", HeadingFontSize, bold: true);
                    break;
                case ReportParagraph paragraph:
                    AddStyledText(page.AddParagraph(), paragraph.Text, "Normal", ParagraphFontSize, bold: false);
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
        var columnCount = ValidateColumns(table);
        if (columnCount == 0)
        {
            return;
        }

        var layout = page.AddTable();
        layout.Borders.Width = Unit.FromPoint(0.5);
        var columnWidth = ColumnWidth(columnCount);
        for (var column = 0; column < columnCount; column++)
        {
            layout.AddColumn(columnWidth);
        }
        var headerWidth = WidthForColumn(columnCount, bold: true);
        var bodyWidth = WidthForColumn(columnCount, bold: false);
        if (table.Columns.Count > 0)
        {
            AddRow(layout, table.Columns, "TableHeader", headingFormat: true, headerWidth);
        }
        foreach (var row in table.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddRow(layout, row, "TableCell", headingFormat: false, bodyWidth);
        }
    }

    // A row never splits across pages and a taller one is clipped, so long cells continue in further rows.
    private static void AddRow(Table layout, IReadOnlyList<string> cells, string styleName, bool headingFormat, WrapWidth width)
    {
        var parts = cells
            .Select(cell => ReportPdfWrap.Lines(ReportPdfText.Prepare(cell, out _), width).Chunk(MaxRowLines).ToArray())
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

    private static void AddStyledText(Paragraph paragraph, string text, string styleName, double fontSize, bool bold)
    {
        var width = WidthForText(fontSize, bold);
        AddLines(paragraph, ReportPdfWrap.Lines(ReportPdfText.Prepare(text, out _), width), styleName);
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
