namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// The three export formats of a test case report and their wire facts. The format token is the file extension too,
/// so a download name never depends on a second table that could drift.
/// </summary>
internal static class ReportFormats
{
    internal const string Xlsx = "xlsx";
    internal const string Docx = "docx";
    internal const string Pdf = "pdf";

    /// <summary>Parses the query token. Lowercase only: the API is strict about its enum-like values.</summary>
    /// <param name="value">The raw query value; may be missing.</param>
    /// <param name="format">The canonical format token when the value is supported; otherwise empty.</param>
    /// <returns>True when the value names a supported format.</returns>
    internal static bool TryParse(string? value, out string format)
    {
        switch (value)
        {
            case Xlsx:
            case Docx:
            case Pdf:
                format = value;
                return true;
            default:
                format = string.Empty;
                return false;
        }
    }

    /// <summary>The media type a browser needs to save the file under its extension.</summary>
    /// <param name="format">A supported format token.</param>
    /// <returns>The IANA media type for the format.</returns>
    internal static string ContentType(string format) => format switch
    {
        Xlsx => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        Docx => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        Pdf => "application/pdf",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported report format."),
    };

    /// <summary>The download name for a report: stable, unique per report, and free of user-supplied text.</summary>
    /// <param name="format">A supported format token.</param>
    /// <param name="reportId">The report the file was rendered from.</param>
    /// <returns>A name such as <c>test-report-&lt;guid&gt;.xlsx</c>.</returns>
    internal static string FileName(string format, Guid reportId)
    {
        ContentType(format);

        return $"test-report-{reportId:D}.{format}";
    }
}
