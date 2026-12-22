using MigraDoc.Rendering;

namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// Renders a report document to PDF through MigraDoc. Output is rejected, never truncated, once it passes the page cap.
/// </summary>
internal static class ReportPdfRenderer
{
    internal const int DefaultMaxPages = 2000;

    /// <summary>Headings, paragraphs and table rows one PDF may carry; layout cost grows with them, so it is bounded before layout.</summary>
    internal const int DefaultMaxRows = 20_000;

    /// <summary>Characters of text one PDF may carry, over all blocks.</summary>
    internal const int DefaultMaxCharacters = 2_000_000;

    internal static void Render(ReportDocument document, Stream output, CancellationToken cancellationToken) =>
        Render(document, output, DefaultMaxPages, cancellationToken);

    internal static void Render(ReportDocument document, Stream output, int maxPages, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RefuseOversize(document);
        ReportPdfFonts.EnsureRegistered();
        var model = ReportPdfLayout.Build(document, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var renderer = new PdfDocumentRenderer { Document = model };
        renderer.RenderDocument();
        cancellationToken.ThrowIfCancellationRequested();

        if (renderer.PageCount > maxPages)
        {
            throw new ReportRenderException(
                "render_too_large",
                $"The report needs more than {maxPages} pages and is rejected rather than truncated.");
        }
        renderer.Save(output, false);
    }

    // The page cap is only known after layout, which is the expensive part; this refuses on counts that are free to take.
    private static void RefuseOversize(ReportDocument document)
    {
        long rows = 0;
        long characters = 0;
        foreach (var section in document.Sections)
        {
            characters += section.Title.Length;
            foreach (var block in section.Blocks)
            {
                switch (block)
                {
                    case ReportHeading heading:
                        rows++;
                        characters += heading.Text.Length;
                        break;
                    case ReportParagraph paragraph:
                        rows++;
                        characters += paragraph.Text.Length;
                        break;
                    case ReportTable table:
                        rows += table.Rows.Count;
                        characters += table.Columns.Sum(cell => (long)cell.Length)
                            + table.Rows.Sum(row => row.Sum(cell => (long)cell.Length));
                        break;
                }
            }
        }

        if (rows > DefaultMaxRows || characters > DefaultMaxCharacters)
        {
            throw new ReportRenderException("render_too_large", "The report is too large for a PDF and is rejected rather than truncated.");
        }
    }
}
