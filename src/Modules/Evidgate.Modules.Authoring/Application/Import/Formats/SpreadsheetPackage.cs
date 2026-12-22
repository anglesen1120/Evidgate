using System.Globalization;
using System.IO.Compression;
using System.Xml;

namespace Evidgate.Modules.Authoring.Application.Import.Formats;

/// <summary>
/// The workbook-level parts of a SpreadsheetML package: the content types, the package and workbook relationships,
/// and the workbook listing its sheets. The flat-table writer and the report writer share them; a package with one
/// sheet and one with many differ only in the sheet names they are given.
/// </summary>
internal static class SpreadsheetPackage
{
    /// <summary>The prefix the workbook's sheet element uses for its officeDocument relationship.</summary>
    private const string RelationshipsPrefix = "r";

    private const string StylesPartName = "xl/styles.xml";
    private const string StylesContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml";
    private const string StylesRelationshipType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles";

    /// <summary>The relationship id of the workbook in the package rels.</summary>
    private const string WorkbookRelationshipId = "rId1";

    /// <summary>The worksheet targets, relative to the workbook part's own directory (<c>xl/</c>).</summary>
    private const string WorksheetTargetPrefix = "worksheets/sheet";

    /// <summary>Writes the content types, package rels, workbook and workbook rels parts for one sheet per name, in order.</summary>
    /// <param name="archive">The archive being written.</param>
    /// <param name="sheetNames">The sheet names, in workbook order; at least one.</param>
    /// <param name="styles">Writes a styles part when given; without it the package declares none.</param>
    internal static void WriteWorkbookParts(ZipArchive archive, IReadOnlyList<string> sheetNames, Action<XmlWriter>? styles = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(sheetNames.Count);
        var styled = styles is not null;

        OoxmlPackage.WritePart(archive, XlsxFormat.ContentTypesPart, writer => WriteContentTypes(writer, sheetNames.Count, styled));
        OoxmlPackage.WritePart(archive, XlsxFormat.PackageRelsPart, WritePackageRelationships);
        OoxmlPackage.WritePart(archive, XlsxFormat.WorkbookPart, writer => WriteWorkbook(writer, sheetNames));
        OoxmlPackage.WritePart(
            archive, XlsxFormat.WorkbookRelsPart, writer => WriteWorkbookRelationships(writer, sheetNames.Count, styled));
        if (styles is not null)
        {
            OoxmlPackage.WritePart(archive, StylesPartName, styles);
        }
    }

    /// <summary>The part name of one worksheet; sheets are numbered from one in workbook order.</summary>
    /// <param name="number">The one-based sheet number.</param>
    /// <returns>The part name, for example <c>xl/worksheets/sheet2.xml</c>.</returns>
    internal static string WorksheetPartName(int number) => XlsxFormat.WorksheetDirectory + "sheet" + Number(number) + ".xml";

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string SheetRelationshipId(int number) => "rId" + Number(number);

    private static string WorksheetTarget(int number) => WorksheetTargetPrefix + Number(number) + ".xml";

    private static void WriteContentTypes(XmlWriter writer, int sheetCount, bool styled)
    {
        writer.WriteStartElement("Types", XlsxFormat.ContentTypesNamespace);

        OoxmlPackage.WriteDefault(writer, OoxmlPackage.RelsExtension, OoxmlPackage.RelationshipsContentType);
        OoxmlPackage.WriteDefault(writer, OoxmlPackage.XmlExtension, OoxmlPackage.XmlContentType);
        OoxmlPackage.WriteOverride(writer, "/" + XlsxFormat.WorkbookPart, XlsxFormat.WorkbookContentType);

        for (var number = 1; number <= sheetCount; number++)
        {
            OoxmlPackage.WriteOverride(writer, "/" + WorksheetPartName(number), XlsxFormat.WorksheetContentType);
        }

        if (styled)
        {
            OoxmlPackage.WriteOverride(writer, "/" + StylesPartName, StylesContentType);
        }

        writer.WriteEndElement();
    }

    private static void WritePackageRelationships(XmlWriter writer)
    {
        writer.WriteStartElement("Relationships", XlsxFormat.PackageRelationshipsNamespace);
        OoxmlPackage.WriteRelationship(
            writer,
            WorkbookRelationshipId,
            XlsxFormat.OfficeDocumentRelationshipType,
            XlsxFormat.WorkbookPart);
        writer.WriteEndElement();
    }

    private static void WriteWorkbook(XmlWriter writer, IReadOnlyList<string> sheetNames)
    {
        writer.WriteStartElement("workbook", XlsxFormat.MainNamespace);
        writer.WriteAttributeString("xmlns", RelationshipsPrefix, null, XlsxFormat.RelationshipsNamespace);

        writer.WriteStartElement("sheets", XlsxFormat.MainNamespace);

        for (var index = 0; index < sheetNames.Count; index++)
        {
            var number = index + 1;

            writer.WriteStartElement("sheet", XlsxFormat.MainNamespace);
            writer.WriteAttributeString("name", sheetNames[index]);
            writer.WriteAttributeString("sheetId", Number(number));
            writer.WriteAttributeString(RelationshipsPrefix, "id", XlsxFormat.RelationshipsNamespace, SheetRelationshipId(number));
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteWorkbookRelationships(XmlWriter writer, int sheetCount, bool styled)
    {
        writer.WriteStartElement("Relationships", XlsxFormat.PackageRelationshipsNamespace);

        for (var number = 1; number <= sheetCount; number++)
        {
            OoxmlPackage.WriteRelationship(
                writer,
                SheetRelationshipId(number),
                XlsxFormat.WorksheetRelationshipType,
                WorksheetTarget(number));
        }

        if (styled)
        {
            OoxmlPackage.WriteRelationship(writer, SheetRelationshipId(sheetCount + 1), StylesRelationshipType, "styles.xml");
        }

        writer.WriteEndElement();
    }
}
