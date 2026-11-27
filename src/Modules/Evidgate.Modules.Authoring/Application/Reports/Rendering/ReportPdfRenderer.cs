using MigraDoc.Rendering;

namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// Renders a report document to PDF through MigraDoc. Output is rejected, never truncated, once it passes the page cap.
/// </summary>
internal static class ReportPdfRenderer
{
    internal const int DefaultMaxPages = 2000;

    internal static void Render(ReportDocument document, Stream output, CancellationToken cancellationToken) =>
        Render(document, output, DefaultMaxPages, cancellationToken);

    internal static void Render(ReportDocument document, Stream output, int maxPages, CancellationToken cancellationToken)
    {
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
}
