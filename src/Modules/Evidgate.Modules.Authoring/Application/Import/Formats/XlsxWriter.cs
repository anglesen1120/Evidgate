using System.Globalization;
using System.IO.Compression;
using System.Xml;

namespace Evidgate.Modules.Authoring.Application.Import.Formats;

/// <summary>
/// Writes the flat row table as a SpreadsheetML package (13.1.1 AC14, T5.2): the five parts a workbook needs —
/// the content types, the package relationships, the workbook, its relationships and one worksheet of inline
/// strings — in a fixed entry order with a fixed timestamp, so two exports of the same rows are byte-identical.
/// </summary>
/// <remarks>
/// <para>
/// The reader is this module's own (<see cref="XlsxReader"/>), so the package is deliberately the smallest one both
/// Excel and that reader accept: no styles, no shared strings, no theme, no document properties — a part this
/// format does not read is a part it does not write (coordinator decision Q1).
/// </para>
/// <para>
/// Text is composed (NFC) and formula-neutralised through <see cref="ImportText"/>, then carried as an inline
/// string with <c>xml:space="preserve"/>; XML-1.0 control characters and unpaired surrogates become <c>_xHHHH_</c>
/// escapes via <see cref="XlsxFormat.Escape"/>. An empty cell is written as no cell at all, which round-trips as
/// an absent value (the table treats empty and absent as the same thing).
/// </para>
/// </remarks>
internal static class XlsxWriter
{
    /// <summary>The one column whose cell is a number rather than text (<c>position</c>).</summary>
    private const string PositionColumnName = "position";

    /// <summary>Writes the whole package to <paramref name="output"/>.</summary>
    /// <param name="rows">The rows to write, in export order (row 2 of the sheet is the first row).</param>
    /// <param name="output">The destination; it may be non-seekable and stays open.</param>
    /// <param name="cancellationToken">Checked between rows.</param>
    /// <returns>A completed task; the parts are written synchronously into the archive's own streams.</returns>
    internal static async Task WriteAsync(
        IReadOnlyList<ImportRow> rows,
        Stream output,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(output);

        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        SpreadsheetPackage.WriteWorkbookParts(archive, [XlsxFormat.SheetName]);

        var worksheet = OoxmlPackage.CreateEntry(archive, XlsxFormat.WorksheetPart);

        await using (var stream = await worksheet.OpenAsync(cancellationToken).ConfigureAwait(false))
        {
            WriteWorksheet(stream, rows, cancellationToken);
        }
    }

    /// <summary>Writes the worksheet: the header row, then one sheet row per import row, in order.</summary>
    /// <param name="target">The worksheet part's stream.</param>
    /// <param name="rows">The rows to write.</param>
    /// <param name="cancellationToken">Checked between rows.</param>
    private static void WriteWorksheet(Stream target, IReadOnlyList<ImportRow> rows, CancellationToken cancellationToken)
    {
        using var writer = XmlWriter.Create(target, OoxmlPackage.Settings());

        writer.WriteStartDocument();
        SpreadsheetCells.WriteSheetData(writer, () =>
        {
            WriteHeaderRow(writer);

            for (var index = 0; index < rows.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                WriteDataRow(writer, rows[index], index + 2);
            }
        });
        writer.WriteEndDocument();
        writer.Flush();
    }

    /// <summary>Writes row 1: the column names of the flat table, in contract order.</summary>
    /// <param name="writer">The sheet's writer.</param>
    private static void WriteHeaderRow(XmlWriter writer)
    {
        SpreadsheetCells.WriteRowStart(writer, 1);

        var names = XlsxFormat.ColumnNames;

        for (var index = 0; index < names.Length; index++)
        {
            SpreadsheetCells.WriteTextCell(writer, SpreadsheetCells.Reference(index + 1, 1), names[index]);
        }

        writer.WriteEndElement();
    }

    /// <summary>Writes one data row: every present text column as an inline string and the position as a number.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="row">The row to write.</param>
    /// <param name="rowNumber">Its 1-based sheet row (the header is row 1).</param>
    private static void WriteDataRow(XmlWriter writer, ImportRow row, int rowNumber)
    {
        SpreadsheetCells.WriteRowStart(writer, rowNumber);

        var names = XlsxFormat.ColumnNames;

        for (var index = 0; index < names.Length; index++)
        {
            var name = names[index];
            var column = index + 1;

            if (string.Equals(name, PositionColumnName, StringComparison.Ordinal))
            {
                if (row.Position is { } position)
                {
                    WriteNumberCell(writer, SpreadsheetCells.Reference(column, rowNumber), position);
                }

                continue;
            }

            if (TextOf(row, name) is { Length: > 0 } text)
            {
                SpreadsheetCells.WriteTextCell(writer, SpreadsheetCells.Reference(column, rowNumber), text);
            }
        }

        writer.WriteEndElement();
    }

    /// <summary>Writes one numeric cell (the position column): a plain <c>v</c> a reader can parse invariantly.</summary>
    /// <param name="writer">The sheet's writer.</param>
    /// <param name="reference">The A1-style cell reference.</param>
    /// <param name="value">The number the cell carries.</param>
    private static void WriteNumberCell(XmlWriter writer, string reference, int value)
    {
        writer.WriteStartElement("c", XlsxFormat.MainNamespace);
        writer.WriteAttributeString("r", reference);
        writer.WriteAttributeString("t", "n");
        writer.WriteStartElement("v", XlsxFormat.MainNamespace);
        writer.WriteString(value.ToString(CultureInfo.InvariantCulture));
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    /// <summary>The text of one table column of <paramref name="row"/>, or null when the column does not apply.</summary>
    /// <param name="row">The row to read.</param>
    /// <param name="column">One name of <see cref="XlsxFormat.ColumnNames"/>.</param>
    /// <returns>The column's text, or null for a column the row's kind leaves empty.</returns>
    private static string? TextOf(ImportRow row, string column) => column switch
    {
        "kind" => ImportRows.KindName(row.Kind),
        "key" => row.Key,
        "parent_key" => row.ParentKey,
        "item_key" => row.ItemKey,
        "node_kind" => row.NodeKind,
        "title" => row.Title,
        "description" => row.Description,
        "precondition" => row.Precondition,
        "steps" => row.StepsJson,
        "priority" => row.Priority,
        "state" => row.State,
        "code" => row.Code,
        _ => null,
    };
}
