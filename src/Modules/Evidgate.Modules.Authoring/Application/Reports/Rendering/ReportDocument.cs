namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// The format-neutral reading of one stored snapshot: ordered sections of plain-text blocks. Every renderer (XLSX, DOCX,
/// PDF) writes this model and nothing else, so the formats cannot drift apart. All text is data, never markup or a formula.
/// </summary>
/// <param name="Language">The snapshot's pinned language, <c>vi</c> or <c>en</c>.</param>
/// <param name="Sections">The sections in the order the snapshot lists them.</param>
internal sealed record ReportDocument(string Language, IReadOnlyList<ReportDocumentSection> Sections);

/// <summary>One section: its snapshot id, its localized title (from the snapshot) and its blocks.</summary>
/// <param name="Id">The section id (<c>test_plan</c>, <c>test_cases</c>, <c>traceability</c>, <c>execution</c>).</param>
/// <param name="Title">The title the snapshot carries in its own language.</param>
/// <param name="Blocks">The blocks in reading order.</param>
internal sealed record ReportDocumentSection(string Id, string Title, IReadOnlyList<ReportBlock> Blocks);

/// <summary>A block of a section; a renderer switches over the three sealed kinds below.</summary>
internal abstract record ReportBlock;

/// <summary>A sub-heading inside a section.</summary>
/// <param name="Text">The heading text.</param>
internal sealed record ReportHeading(string Text) : ReportBlock;

/// <summary>A plain paragraph, such as an empty-state note or free text the author wrote.</summary>
/// <param name="Text">The paragraph text; may contain line breaks the author typed.</param>
internal sealed record ReportParagraph(string Text) : ReportBlock;

/// <summary>A table of text cells. An empty <paramref name="Columns"/> list means a header-less table.</summary>
/// <param name="Columns">The column headers, or none.</param>
/// <param name="Rows">The rows; each has exactly as many cells as there are columns (or as the widest row for a header-less table).</param>
internal sealed record ReportTable(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows) : ReportBlock;

/// <summary>A snapshot or document the renderers cannot honestly produce; the download answers it, never a partial file.</summary>
internal sealed class ReportRenderException(string code, string message) : Exception(message)
{
    /// <summary>A stable machine code: <c>unsupported_schema</c>, <c>unknown_section</c>, <c>malformed_payload</c> or <c>render_too_large</c>.</summary>
    public string Code { get; } = code;
}
