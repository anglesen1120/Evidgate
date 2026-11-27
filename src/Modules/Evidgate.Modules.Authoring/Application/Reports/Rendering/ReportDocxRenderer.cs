using System.IO.Compression;
using System.Xml;
using Evidgate.Modules.Authoring.Application.Import.Formats;

namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// Writes a report document as a WordprocessingML (.docx) package: one Heading 1 per section, Heading 2 per sub-heading,
/// one paragraph per paragraph block and one Table Grid table per table block. The package holds no macros, fields,
/// hyperlinks or external relationships, so opening it never runs or fetches anything.
/// </summary>
/// <remarks>
/// <para>
/// Text goes through the same storable and composed (NFC) rule as the spreadsheet carrier, then through
/// <see cref="XlsxFormat.Escape"/>, the OOXML <c>ST_Xstring</c> rule shared by every WordprocessingML part. XML-1.0
/// illegal characters become <c>_xHHHH_</c>; a literal <c>_xHHHH_</c> becomes <c>_x005F_xHHHH_</c> so it reads back as typed. Formula
/// neutralisation is deliberately absent: a document is not a spreadsheet, and a leading apostrophe would be
/// visible text in Word.
/// </para>
/// <para>
/// The parts are streamed through <see cref="XmlWriter"/> with the shared <see cref="OoxmlPackage"/> profile, so the
/// same document always produces the same bytes. A cancellation or a refusal after the first part is written leaves a
/// partial archive on the stream; the caller discards the response on any exception, so no partial file is served.
/// </para>
/// </remarks>
internal static class ReportDocxRenderer
{
    /// <summary>The most table rows one document may carry across all its tables; past it the export is refused, never truncated.</summary>
    internal const int DefaultMaxRows = 200_000;

    private const string WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private const string StylesRelationshipType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles";
    private const string DocumentContentType =
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
    private const string StylesContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml";
    private const string DocumentPart = "word/document.xml";
    private const string StylesPart = "word/styles.xml";
    private const string DocumentRelsPart = "word/_rels/document.xml.rels";
    private const string TableStyle = "TableGrid";
    private const string LineBreakPattern = "\r\n";

    /// <summary>Renders the document, refusing a document whose table rows pass <see cref="DefaultMaxRows"/>.</summary>
    internal static void Render(ReportDocument document, Stream output, CancellationToken cancellationToken) =>
        Render(document, output, DefaultMaxRows, cancellationToken);

    /// <summary>Renders the document, refusing a document whose table rows pass <paramref name="maxRows"/>.</summary>
    internal static void Render(ReportDocument document, Stream output, int maxRows, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var locale = Locale(document.Language);
        if (CountRows(document) > maxRows)
        {
            throw new ReportRenderException(
                "render_too_large",
                $"The report has more than {maxRows} table rows and is rejected rather than truncated.");
        }

        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        WritePart(archive, XlsxFormat.ContentTypesPart, WriteContentTypes);
        WritePart(archive, XlsxFormat.PackageRelsPart, WritePackageRelationships);
        WritePart(archive, DocumentRelsPart, WriteDocumentRelationships);
        WritePart(archive, StylesPart, writer => WriteStyles(writer, locale));
        cancellationToken.ThrowIfCancellationRequested();
        WritePart(archive, DocumentPart, writer => WriteBody(writer, document, cancellationToken));
    }

    private static string Locale(string language) => language switch
    {
        "vi" => "vi-VN",
        "en" => "en-US",
        _ => throw new ReportRenderException("unsupported_schema", "The report language is not one this renderer knows."),
    };

    private static long CountRows(ReportDocument document) =>
        document.Sections.SelectMany(section => section.Blocks).OfType<ReportTable>().Sum(table => (long)table.Rows.Count);

    private static void WritePart(ZipArchive archive, string name, Action<XmlWriter> body)
    {
        var entry = OoxmlPackage.CreateEntry(archive, name);
        using var stream = entry.Open();
        OoxmlPackage.WriteDocument(stream, body);
    }

    private static void WriteContentTypes(XmlWriter writer)
    {
        writer.WriteStartElement("Types", XlsxFormat.ContentTypesNamespace);
        OoxmlPackage.WriteDefault(writer, OoxmlPackage.RelsExtension, OoxmlPackage.RelationshipsContentType);
        OoxmlPackage.WriteDefault(writer, OoxmlPackage.XmlExtension, OoxmlPackage.XmlContentType);
        OoxmlPackage.WriteOverride(writer, "/" + DocumentPart, DocumentContentType);
        OoxmlPackage.WriteOverride(writer, "/" + StylesPart, StylesContentType);
        writer.WriteEndElement();
    }

    private static void WritePackageRelationships(XmlWriter writer)
    {
        writer.WriteStartElement("Relationships", XlsxFormat.PackageRelationshipsNamespace);
        OoxmlPackage.WriteRelationship(writer, "rId1", XlsxFormat.OfficeDocumentRelationshipType, DocumentPart);
        writer.WriteEndElement();
    }

    private static void WriteDocumentRelationships(XmlWriter writer)
    {
        writer.WriteStartElement("Relationships", XlsxFormat.PackageRelationshipsNamespace);
        OoxmlPackage.WriteRelationship(writer, "rId1", StylesRelationshipType, "styles.xml");
        writer.WriteEndElement();
    }

    private static void WriteBody(XmlWriter writer, ReportDocument document, CancellationToken cancellationToken)
    {
        writer.WriteStartElement("w", "document", WordNamespace);
        writer.WriteStartElement("w", "body", WordNamespace);
        foreach (var section in document.Sections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteParagraph(writer, "Heading1", section.Title);
            foreach (var block in section.Blocks)
            {
                WriteBlock(writer, block, cancellationToken);
            }
        }

        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteBlock(XmlWriter writer, ReportBlock block, CancellationToken cancellationToken)
    {
        switch (block)
        {
            case ReportHeading heading:
                WriteParagraph(writer, "Heading2", heading.Text);
                break;
            case ReportParagraph paragraph:
                WriteParagraph(writer, null, paragraph.Text);
                break;
            case ReportTable table:
                WriteTable(writer, table, cancellationToken);
                break;
            default:
                throw new ReportRenderException("malformed_payload", "A report block is of a kind this renderer does not know.");
        }
    }

    private static void WriteParagraph(XmlWriter writer, string? style, string text)
    {
        writer.WriteStartElement("w", "p", WordNamespace);
        if (style is not null)
        {
            writer.WriteStartElement("w", "pPr", WordNamespace);
            WriteValue(writer, "pStyle", style);
            writer.WriteEndElement();
        }

        writer.WriteStartElement("w", "r", WordNamespace);
        var lines = Lines(Clean(text));
        for (var index = 0; index < lines.Length; index++)
        {
            if (index > 0)
            {
                writer.WriteStartElement("w", "br", WordNamespace);
                writer.WriteEndElement();
            }

            writer.WriteStartElement("w", "t", WordNamespace);
            writer.WriteAttributeString("xml", "space", XmlNamespace, "preserve");
            writer.WriteString(lines[index]);
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteTable(XmlWriter writer, ReportTable table, CancellationToken cancellationToken)
    {
        if (table.Columns.Count == 0 && table.Rows.Count == 0)
        {
            return;
        }

        writer.WriteStartElement("w", "tbl", WordNamespace);
        writer.WriteStartElement("w", "tblPr", WordNamespace);
        WriteValue(writer, "tblStyle", TableStyle);
        writer.WriteEndElement();
        writer.WriteStartElement("w", "tblGrid", WordNamespace);
        for (var column = 0; column < ColumnCount(table); column++)
        {
            writer.WriteStartElement("w", "gridCol", WordNamespace);
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        if (table.Columns.Count > 0)
        {
            WriteRow(writer, table.Columns, header: true);
        }

        foreach (var row in table.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteRow(writer, row, header: false);
        }

        writer.WriteEndElement();
    }

    private static int ColumnCount(ReportTable table) =>
        table.Columns.Count > 0 ? table.Columns.Count : table.Rows.Count > 0 ? table.Rows[0].Count : 0;

    private static void WriteRow(XmlWriter writer, IReadOnlyList<string> cells, bool header)
    {
        writer.WriteStartElement("w", "tr", WordNamespace);
        if (header)
        {
            // The header repeats on every page the table spans; a data row must not claim the flag.
            writer.WriteStartElement("w", "trPr", WordNamespace);
            writer.WriteStartElement("w", "tblHeader", WordNamespace);
            writer.WriteEndElement();
            writer.WriteEndElement();
        }

        foreach (var cell in cells)
        {
            writer.WriteStartElement("w", "tc", WordNamespace);
            WriteParagraph(writer, null, cell);
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
    }

    private static void WriteStyles(XmlWriter writer, string locale)
    {
        writer.WriteStartElement("w", "styles", WordNamespace);
        writer.WriteStartElement("w", "docDefaults", WordNamespace);
        writer.WriteStartElement("w", "rPrDefault", WordNamespace);
        writer.WriteStartElement("w", "rPr", WordNamespace);
        WriteValue(writer, "lang", locale);
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
        WriteNormalStyle(writer);
        WriteHeadingStyle(writer, "Heading1", "heading 1", outlineLevel: 0, halfPoints: 32);
        WriteHeadingStyle(writer, "Heading2", "heading 2", outlineLevel: 1, halfPoints: 26);
        WriteTableStyle(writer);
        writer.WriteEndElement();
    }

    private static void WriteNormalStyle(XmlWriter writer)
    {
        WriteStyleStart(writer, "paragraph", "Normal", "Normal", isDefault: true);
        writer.WriteEndElement();
    }

    private static void WriteHeadingStyle(XmlWriter writer, string id, string name, int outlineLevel, int halfPoints)
    {
        WriteStyleStart(writer, "paragraph", id, name, isDefault: false);
        WriteValue(writer, "basedOn", "Normal");
        WriteValue(writer, "next", "Normal");
        writer.WriteStartElement("w", "qFormat", WordNamespace);
        writer.WriteEndElement();
        writer.WriteStartElement("w", "pPr", WordNamespace);
        writer.WriteStartElement("w", "keepNext", WordNamespace);
        writer.WriteEndElement();
        WriteValue(writer, "outlineLvl", outlineLevel.ToString(System.Globalization.CultureInfo.InvariantCulture));
        writer.WriteEndElement();
        writer.WriteStartElement("w", "rPr", WordNamespace);
        writer.WriteStartElement("w", "b", WordNamespace);
        writer.WriteEndElement();
        WriteValue(writer, "sz", halfPoints.ToString(System.Globalization.CultureInfo.InvariantCulture));
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteTableStyle(XmlWriter writer)
    {
        WriteStyleStart(writer, "table", TableStyle, "Table Grid", isDefault: false);
        writer.WriteStartElement("w", "tblPr", WordNamespace);
        writer.WriteStartElement("w", "tblBorders", WordNamespace);
        foreach (var side in new[] { "top", "left", "bottom", "right", "insideH", "insideV" })
        {
            writer.WriteStartElement("w", side, WordNamespace);
            writer.WriteAttributeString("w", "val", WordNamespace, "single");
            writer.WriteAttributeString("w", "sz", WordNamespace, "4");
            writer.WriteAttributeString("w", "space", WordNamespace, "0");
            writer.WriteAttributeString("w", "color", WordNamespace, "auto");
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteStyleStart(XmlWriter writer, string type, string id, string name, bool isDefault)
    {
        writer.WriteStartElement("w", "style", WordNamespace);
        writer.WriteAttributeString("w", "type", WordNamespace, type);
        if (isDefault)
        {
            writer.WriteAttributeString("w", "default", WordNamespace, "1");
        }

        writer.WriteAttributeString("w", "styleId", WordNamespace, id);
        WriteValue(writer, "name", name);
    }

    private static void WriteValue(XmlWriter writer, string element, string value)
    {
        writer.WriteStartElement("w", element, WordNamespace);
        writer.WriteAttributeString("w", "val", WordNamespace, value);
        writer.WriteEndElement();
    }

    /// <summary>
    /// The text as the carrier stores it: composed, with XML-illegal characters and literal <c>_xHHHH_</c> sequences
    /// escaped per <c>ST_Xstring</c>. A value the storable rule refuses (NUL, a lone surrogate, a noncharacter) cannot
    /// be written at all, so it fails the render rather than being silently dropped.
    /// </summary>
    private static string Clean(string value)
    {
        var composed = ImportText.Normalise(value, out var invalid);
        if (invalid || composed is null)
        {
            throw new ReportRenderException("malformed_payload", "A report text holds a character the document cannot store.");
        }

        return XlsxFormat.Escape(composed);
    }

    /// <summary>
    /// Splits text into the lines a paragraph carries; each line break becomes one <c>w:br</c>. <c>\r</c> is split
    /// too, because XML parsers fold it into <c>\n</c> and a document must read back the same as the model.
    /// </summary>
    private static string[] Lines(string text) =>
        text.Replace(LineBreakPattern, "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
}
