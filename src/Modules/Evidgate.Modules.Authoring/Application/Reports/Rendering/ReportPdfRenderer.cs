using MigraDoc.Rendering;

namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// Renders a report document to PDF through MigraDoc. Limits are checked before layout starts and the result is
/// refused, never truncated: a PDF limit raises <see cref="ReportPdfLimitException"/>.
/// </summary>
internal static class ReportPdfRenderer
{
    internal const int DefaultMaxPages = 2000;

    /// <summary>Headings, paragraphs, table rows and table header rows one PDF may carry; refused before layout.</summary>
    internal const int DefaultMaxRows = 6_500;

    /// <summary>
    /// Characters of text one PDF may carry, over all blocks; refused before layout. Lowered from 2,000,000 after
    /// measuring the worst short-word report at 2,000,000 characters and 30,000 lines under a 384 MiB GC heap with a
    /// 64 MiB live baseline, which ran out of memory; 1,500,000 completes with about 50 MiB of committed headroom.
    /// </summary>
    internal const int DefaultMaxCharacters = 1_500_000;

    /// <summary>Physical lines after wrapping one PDF may carry; refused before layout.</summary>
    internal const int DefaultMaxLines = 30_000;

    internal static void Render(ReportDocument document, Stream output, CancellationToken cancellationToken) =>
        Render(document, output, DefaultMaxPages, cancellationToken);

    internal static void Render(ReportDocument document, Stream output, int maxPages, CancellationToken cancellationToken) =>
        RenderCore(document, output, maxPages, cancellationToken);

    private static void RenderCore(ReportDocument document, Stream output, int maxPages, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ReportPdfFonts.EnsureRegistered();
        var markerNotice = ReportPdfLayout.Measure(document, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var model = ReportPdfLayout.Build(document, markerNotice, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var renderer = new PdfDocumentRenderer { Document = model };
        renderer.RenderDocument();
        cancellationToken.ThrowIfCancellationRequested();

        if (renderer.PageCount > maxPages)
        {
            throw new ReportPdfLimitException(
                "pdf_pages",
                maxPages,
                renderer.PageCount,
                $"the report needs more than {maxPages} pages, over the PDF limit; download it as XLSX or DOCX instead");
        }
        renderer.Save(output, false);
    }
}

/// <summary>A PDF render limit was exceeded before or after layout; the download answers 422 with this reason.</summary>
internal sealed class ReportPdfLimitException(string reason, long limit, long actual, string message) : Exception(message)
{
    /// <summary>The limit's name: <c>pdf_rows</c>, <c>pdf_characters</c>, <c>pdf_lines</c> or <c>pdf_pages</c>.</summary>
    public string Reason { get; } = reason;

    /// <summary>The configured limit.</summary>
    public long Limit { get; } = limit;

    /// <summary>The measured value that crossed it.</summary>
    public long Actual { get; } = actual;
}
