using System.Globalization;
using System.Text;
using System.Xml;

namespace Evidgate.Modules.Authoring.Application.Import.Formats;

/// <summary>The SpreadsheetML row and cell elements shared by the flat-table and report workbook writers.</summary>
internal static class SpreadsheetCells
{
    /// <summary>Starts one <c>row</c> element with its explicit number.</summary>
    /// <param name="writer">The worksheet's writer.</param>
    /// <param name="rowNumber">The one-based row number.</param>
    internal static void WriteRowStart(XmlWriter writer, int rowNumber)
    {
        writer.WriteStartElement("row", XlsxFormat.MainNamespace);
        writer.WriteAttributeString("r", rowNumber.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Writes the worksheet root and its sheetData around the rows the body writes.</summary>
    /// <param name="writer">The worksheet's writer.</param>
    /// <param name="body">Writes the rows, in order.</param>
    /// <param name="preamble">Writes the elements the schema puts before the rows, such as column widths.</param>
    internal static void WriteSheetData(XmlWriter writer, Action body, Action? preamble = null)
    {
        writer.WriteStartElement("worksheet", XlsxFormat.MainNamespace);
        preamble?.Invoke();
        writer.WriteStartElement("sheetData", XlsxFormat.MainNamespace);
        body();
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    /// <summary>Writes one inline-string cell; whitespace is preserved and control characters are escaped.</summary>
    /// <param name="writer">The worksheet's writer.</param>
    /// <param name="reference">The cell's A1-style reference.</param>
    /// <param name="value">The text the cell carries, before composing and neutralising.</param>
    internal static void WriteTextCell(XmlWriter writer, string reference, string value) =>
        WriteCarriedTextCell(writer, reference, OoxmlPackage.CarriedValue(value));

    /// <summary>Writes one inline-string cell from text already composed and neutralised.</summary>
    /// <remarks>Split out so a caller can check the carried length before writing; escaping happens here, once.</remarks>
    /// <param name="writer">The worksheet's writer.</param>
    /// <param name="reference">The cell's A1-style reference.</param>
    /// <param name="carried">The composed, neutralised text, not yet escaped.</param>
    /// <param name="style">The cell format index in the styles part, or null for a package without one.</param>
    internal static void WriteCarriedTextCell(XmlWriter writer, string reference, string carried, string? style = null)
    {
        writer.WriteStartElement("c", XlsxFormat.MainNamespace);
        writer.WriteAttributeString("r", reference);
        if (style is not null)
        {
            writer.WriteAttributeString("s", style);
        }
        writer.WriteAttributeString("t", "inlineStr");
        writer.WriteStartElement("is", XlsxFormat.MainNamespace);
        writer.WriteStartElement("t", XlsxFormat.MainNamespace);
        writer.WriteAttributeString("xml", "space", null, "preserve");
        writer.WriteString(XlsxFormat.Escape(carried));
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    /// <summary>The A1-style reference of one cell; columns past <c>Z</c> continue as <c>AA</c>, <c>AB</c>…</summary>
    /// <param name="column">The one-based column number.</param>
    /// <param name="rowNumber">The one-based row number.</param>
    /// <returns>The reference, for example <c>B7</c> or <c>AA1</c>.</returns>
    internal static string Reference(int column, int rowNumber)
    {
        var letters = new StringBuilder();

        for (var rest = column; rest > 0; rest = (rest - 1) / 26)
        {
            letters.Insert(0, (char)('A' + (rest - 1) % 26));
        }

        return letters.Append(rowNumber.ToString(CultureInfo.InvariantCulture)).ToString();
    }
}
