using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Evidgate.Modules.Authoring.Application.Import.Formats;

/// <summary>
/// The OPC plumbing the hand-written OOXML writers share: fixed-stamp zip entries, the one XML writer profile, the
/// content-type and relationship elements, and the text a cell carries. The XLSX and DOCX writers both stamp,
/// serialise and escape their parts through it, so the two packages behave the same way.
/// </summary>
internal static class OoxmlPackage
{
    /// <summary>
    /// The stamp every entry carries: the earliest a zip can express. A fixed stamp is what makes two exports of
    /// one tree byte-identical — a clock reading would leak the export time into the file.
    /// </summary>
    internal static readonly DateTimeOffset FixedTimestamp = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The content type of the package's relationship parts.</summary>
    internal const string RelationshipsContentType = "application/vnd.openxmlformats-package.relationships+xml";

    /// <summary>The content type of a plain XML part.</summary>
    internal const string XmlContentType = "application/xml";

    /// <summary>The package's document-properties-free shape: the only extension defaults it declares.</summary>
    internal const string RelsExtension = "rels";

    /// <summary>The second extension default the content types declare.</summary>
    internal const string XmlExtension = "xml";

    /// <summary>Creates one entry with the fixed stamp every entry of the package carries.</summary>
    /// <param name="archive">The archive being written.</param>
    /// <param name="name">The entry's part name.</param>
    /// <returns>The created entry.</returns>
    internal static ZipArchiveEntry CreateEntry(ZipArchive archive, string name)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = FixedTimestamp;

        return entry;
    }

    /// <summary>Writes one part as a stamped archive entry.</summary>
    /// <param name="archive">The archive being written.</param>
    /// <param name="name">The part name.</param>
    /// <param name="body">Writes the part's elements into the given writer.</param>
    internal static void WritePart(ZipArchive archive, string name, Action<XmlWriter> body)
    {
        var entry = CreateEntry(archive, name);
        using var stream = entry.Open();
        WriteDocument(stream, body);
    }

    /// <summary>Writes one part's XML into an entry stream; synchronous on purpose (an entry stream's synchronous
    /// writes are what the archive buffers, and every write call would otherwise be a task of its own).</summary>
    /// <param name="target">The entry's stream.</param>
    /// <param name="body">Writes the part's elements into the given writer.</param>
    internal static void WriteDocument(Stream target, Action<XmlWriter> body)
    {
        using var writer = XmlWriter.Create(target, Settings());

        writer.WriteStartDocument();
        body(writer);
        writer.WriteEndDocument();
        writer.Flush();
    }

    /// <summary>The one writer profile every part uses: UTF-8 without a BOM, no indentation, no extra whitespace.</summary>
    /// <returns>The settings.</returns>
    internal static XmlWriterSettings Settings() => new()
    {
        Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        Indent = false,
        CloseOutput = false,
    };

    /// <summary>Writes one <c>Default</c> element of the content types.</summary>
    /// <param name="writer">The part's writer.</param>
    /// <param name="extension">The file extension the default covers.</param>
    /// <param name="contentType">Its content type.</param>
    internal static void WriteDefault(XmlWriter writer, string extension, string contentType)
    {
        writer.WriteStartElement("Default", XlsxFormat.ContentTypesNamespace);
        writer.WriteAttributeString("Extension", extension);
        writer.WriteAttributeString("ContentType", contentType);
        writer.WriteEndElement();
    }

    /// <summary>Writes one <c>Override</c> element of the content types.</summary>
    /// <param name="writer">The part's writer.</param>
    /// <param name="partName">The part's absolute name inside the package.</param>
    /// <param name="contentType">Its content type.</param>
    internal static void WriteOverride(XmlWriter writer, string partName, string contentType)
    {
        writer.WriteStartElement("Override", XlsxFormat.ContentTypesNamespace);
        writer.WriteAttributeString("PartName", partName);
        writer.WriteAttributeString("ContentType", contentType);
        writer.WriteEndElement();
    }

    /// <summary>Writes one <c>Relationship</c> element.</summary>
    /// <param name="writer">The part's writer.</param>
    /// <param name="id">The relationship id a part references it by.</param>
    /// <param name="type">The relationship type.</param>
    /// <param name="target">The target, relative to the part that owns the rels.</param>
    internal static void WriteRelationship(XmlWriter writer, string id, string type, string target)
    {
        writer.WriteStartElement("Relationship", XlsxFormat.PackageRelationshipsNamespace);
        writer.WriteAttributeString("Id", id);
        writer.WriteAttributeString("Type", type);
        writer.WriteAttributeString("Target", target);
        writer.WriteEndElement();
    }

    /// <summary>The text a cell carries before escaping: composed (NFC) and formula-neutralised.</summary>
    /// <param name="value">The text the cell carries.</param>
    /// <returns>The composed, neutralised text; its length is what a spreadsheet's cell limit counts.</returns>
    internal static string CarriedValue(string value)
    {
        // Normalise first: the export writes NFC. A value this process cannot compose is impossible from the
        // write path, which refuses it; writing it unchanged keeps the export honest instead of repairing it.
        var normalised = ImportText.Normalise(value, out var invalid);

        return ImportText.NeutraliseForSpreadsheet(invalid ? value : normalised ?? value);
    }
}
