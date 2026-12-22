using System.Collections;
using System.IO.Compression;
using System.Xml.Linq;
using Evidgate.Modules.Authoring.Application.Import.Formats;
using Evidgate.Modules.Authoring.Application.Reports.Rendering;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed class ReportXlsxRendererTests
{
    private static readonly XNamespace Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly string[] SingleCell = ["Cell"];
    private static readonly string[] SeparatedBlockRows = ["Manual", "", "Heading", "", "Paragraph", "", "Column", "Cell"];
    private static readonly string[] EmptyParagraphRows = ["Manual", ""];

    // XML parsing folds a literal CR to LF, so both sides are compared with CR normalised.
    private static string[] LineEndings(IEnumerable<string> values) =>
        values.Select(value => value.Replace("\r\n", "\n").Replace('\r', '\n')).ToArray();

    [Theory]
    [InlineData("vi")]
    [InlineData("en")]
    public void Render_Snapshot_SectionsAndCellValuesMatchDocument(string language)
    {
        var document = ReportRenderFixtures.Document(language);
        using var stream = Render(document);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var workbook = Part(archive, "xl/workbook.xml");
        workbook.Descendants(Spreadsheet + "sheet").Select(sheet => (string?)sheet.Attribute("name"))
            .ShouldBe(document.Sections.Select(section => section.Title));
        archive.Entries.Count(entry => entry.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal))
            .ShouldBe(document.Sections.Count);
        for (var index = 0; index < document.Sections.Count; index++)
        {
            var sheet = Part(archive, $"xl/worksheets/sheet{index + 1}.xml");
            var actual = sheet.Descendants(Spreadsheet + "t").Select(cell => XlsxFormat.Unescape(cell.Value));
            actual.ShouldBe(Texts(document.Sections[index]).Select(ImportText.NeutraliseForSpreadsheet));
            sheet.Descendants(Spreadsheet + "c").ShouldAllBe(cell => (string?)cell.Attribute("t") == "inlineStr");
            sheet.Descendants(Spreadsheet + "f").ShouldBeEmpty();
        }
    }

    [Theory]
    [InlineData("vi")]
    [InlineData("en")]
    public void Render_Snapshot_EveryUsedColumnHasAWidthAndEveryCellWraps(string language)
    {
        using var stream = Render(ReportRenderFixtures.Document(language));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var formats = Part(archive, "xl/styles.xml").Root!.Element(Spreadsheet + "cellXfs")!.Elements().ToArray();
        foreach (var entry in archive.Entries.Where(entry => entry.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal)))
        {
            var sheet = Part(archive, entry.FullName);
            var widths = sheet.Descendants(Spreadsheet + "col")
                .SelectMany(column => Enumerable.Range(
                    (int)column.Attribute("min")!, (int)column.Attribute("max")! - (int)column.Attribute("min")! + 1))
                .ToHashSet();
            foreach (var cell in sheet.Descendants(Spreadsheet + "c"))
            {
                var index = ((string)cell.Attribute("r")!).TakeWhile(char.IsAsciiLetter)
                    .Aggregate(0, (total, letter) => total * 26 + letter - 'A' + 1);
                widths.ShouldContain(index);
                var alignment = formats[(int)cell.Attribute("s")!].Element(Spreadsheet + "alignment").ShouldNotBeNull();
                ((string?)alignment.Attribute("wrapText")).ShouldBe("1");
                ((string?)alignment.Attribute("vertical")).ShouldBe("top");
            }
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void Render_PinnedSnapshotValues_KeepsStrategyAndEnvironment(string language)
    {
        using var stream = Render(ReportRenderFixtures.Document(language));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var text = Part(archive, "xl/worksheets/sheet1.xml").Descendants(Spreadsheet + "t")
            .Select(cell => XlsxFormat.Unescape(cell.Value)).ToArray();

        text.ShouldContain("PINNED strategy sentinel");
        text.ShouldContain("PINNED environment sentinel");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void Render_AbsentExecution_KeepsNotesWithoutInventingResults(string language)
    {
        var payload = ReportRenderFixtures.Payload(language, execution: false);
        var execution = payload.GetProperty("sections").EnumerateArray()
            .Single(section => section.GetProperty("id").GetString() == "execution").GetProperty("data");
        using var stream = Render(ReportDocumentMapper.Map(payload));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var text = Part(archive, "xl/worksheets/sheet4.xml").Descendants(Spreadsheet + "t")
            .Select(cell => XlsxFormat.Unescape(cell.Value)).ToArray();

        text.ShouldContain(execution.GetProperty("release_decision").GetProperty("note").GetString()!);
        text.ShouldContain(execution.GetProperty("manual").GetProperty("note").GetString()!);
        text.ShouldNotContain("total_cases");
        text.ShouldNotContain("Total cases");
        text.ShouldNotContain("Tổng số ca kiểm thử");
        text.ShouldNotContain("PASS");
    }

    [Theory]
    [InlineData("vi")]
    [InlineData("en")]
    public void Render_HostileSnapshot_TextRemainsInertAndXmlParses(string language)
    {
        var document = ReportRenderFixtures.Document(language, hostile: true);
        using var stream = Render(document);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            using var part = entry.Open();
            var xml = XDocument.Load(part);
            xml.Descendants(Spreadsheet + "f").ShouldBeEmpty();
        }

        for (var index = 0; index < document.Sections.Count; index++)
        {
            var actual = Part(archive, $"xl/worksheets/sheet{index + 1}.xml")
                .Descendants(Spreadsheet + "t").Select(cell => XlsxFormat.Unescape(cell.Value));
            LineEndings(actual).ShouldBe(
                LineEndings(Texts(document.Sections[index]).Select(ImportText.NeutraliseForSpreadsheet)));
        }
    }

    [Theory]
    [InlineData("=SUM(1+1)")]
    [InlineData("+1")]
    [InlineData("-1")]
    [InlineData("@A1")]
    [InlineData("\ttext")]
    [InlineData("\rtext")]
    [InlineData("'=SUM(1+1)")]
    [InlineData("<script>&amp;</script>\u0001😀Tiếng Việt")]
    public void Render_HostileCell_UsesExportNeutralisation(string text)
    {
        using var stream = Render(Single(text));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var sheet = Part(archive, "xl/worksheets/sheet1.xml");
        var values = sheet.Descendants(Spreadsheet + "t").Select(cell => XlsxFormat.Unescape(cell.Value)).ToArray();
        LineEndings(values).ShouldBe(LineEndings(new[] { "Manual", ImportText.NeutraliseForSpreadsheet(text) }));
        sheet.Descendants(Spreadsheet + "f").ShouldBeEmpty();
    }

    [Fact]
    public void Render_InvalidAndCollidingNames_UsesSafeUniqueSectionIds()
    {
        string[] titles = ["'A[]:*?/\\'", "A", "", new('x', 40), new('X', 40), "😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀"];
        var document = new ReportDocument("en", titles.Select((title, index) =>
            new ReportDocumentSection($"section_{index}", title, [])).ToArray());
        using var stream = Render(document);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var names = Part(archive, "xl/workbook.xml").Descendants(Spreadsheet + "sheet")
            .Select(sheet => (string?)sheet.Attribute("name") ?? "").ToArray();
        names[0].ShouldBe("A");
        names[1].ShouldBe("section_1");
        names[2].ShouldBe("section_2");
        names[3].ShouldBe(new string('x', 31));
        names[4].ShouldBe("section_4");
        names.ShouldAllBe(name => name.Length > 0 && name.Length <= 31 && !"[]:*?/\\".Any(name.Contains)
            && !name.StartsWith('\'') && !name.EndsWith('\''));
        names.Distinct(StringComparer.OrdinalIgnoreCase).Count().ShouldBe(names.Length);
        foreach (var name in names)
        {
            char.IsHighSurrogate(name[^1]).ShouldBeFalse();
        }
    }

    [Theory]
    [InlineData(32767, false)]
    [InlineData(32768, true)]
    public void Render_CellLength_EnforcesExcelLimit(int length, bool refuses)
    {
        var document = Single(new string('x', length));
        if (refuses)
        {
            Should.Throw<ReportRenderException>(() => { using var result = Render(document); })
                .Code.ShouldBe("render_too_large");
        }
        else
        {
            using var result = Render(document);
            result.Length.ShouldBeGreaterThan(0);
        }
    }

    [Fact]
    public void Render_NeutralisationExceedsCellLimit_RefusesInsteadOfTruncating()
    {
        using var accepted = Render(Single("=" + new string('x', 32765)));
        Should.Throw<ReportRenderException>(() => { using var result = Render(Single("=" + new string('x', 32766))); })
            .Code.ShouldBe("render_too_large");
    }

    [Fact]
    public void Render_TooManyRows_RefusesBeforeEnumeratingTable()
    {
        var table = new ReportTable([], new UnreadRows(1_048_577));
        var document = new ReportDocument("en", [new("manual", "Manual", [table])]);
        Should.Throw<ReportRenderException>(() => { using var result = Render(document); })
            .Code.ShouldBe("render_too_large");
    }

    [Fact]
    public void Render_Blocks_SeparatesWithExactlyOneBlankRow()
    {
        var document = new ReportDocument("en", [new("manual", "Manual", [
            new ReportHeading("Heading"), new ReportParagraph("Paragraph"),
            new ReportTable(["Column"], [SingleCell])])]);
        using var stream = Render(document);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var rows = Part(archive, "xl/worksheets/sheet1.xml").Descendants(Spreadsheet + "row")
            .Select(row => string.Join("|", row.Descendants(Spreadsheet + "t").Select(cell => cell.Value))).ToArray();
        rows.ShouldBe(SeparatedBlockRows);
    }

    [Theory]
    [InlineData("vi")]
    [InlineData("en")]
    public void Render_SameDocument_ProducesIdenticalBytes(string language)
    {
        var document = ReportRenderFixtures.Document(language, hostile: true);
        using var first = Render(document);
        using var second = Render(document);
        first.ToArray().ShouldBe(second.ToArray());
        using var archive = new ZipArchive(first, ZipArchiveMode.Read);
        archive.Entries.ShouldAllBe(entry => entry.LastWriteTime.DateTime == new DateTime(1980, 1, 1));
    }

    [Fact]
    public void Render_EmptyParagraphAndSection_ProducesReadableWorksheet()
    {
        using var stream = Render(Single(""));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        Part(archive, "xl/worksheets/sheet1.xml").Descendants(Spreadsheet + "t")
            .Select(text => text.Value).ShouldBe(EmptyParagraphRows);
        using var empty = Render(new ReportDocument("vi", [new("execution", "Thực thi", [])]));
        empty.Length.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void Render_Cancelled_ThrowsAndLeavesDestinationOpen()
    {
        using var output = new MemoryStream();
        Should.Throw<OperationCanceledException>(() =>
            ReportXlsxRenderer.Render(Single("text"), output, new CancellationToken(true)));
        output.CanWrite.ShouldBeTrue();
    }

    internal static MemoryStream Render(ReportDocument document)
    {
        var output = new MemoryStream();
        try
        {
            ReportXlsxRenderer.Render(document, output, CancellationToken.None);
            output.Position = 0;
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    internal static XDocument Part(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name).ShouldNotBeNull();
        using var stream = entry.Open();
        return XDocument.Load(stream);
    }

    internal static IEnumerable<string> Texts(ReportDocumentSection section)
    {
        yield return section.Title;
        foreach (var block in section.Blocks)
        {
            switch (block)
            {
                case ReportHeading heading:
                    yield return heading.Text;
                    break;
                case ReportParagraph paragraph:
                    yield return paragraph.Text;
                    break;
                case ReportTable table:
                    foreach (var column in table.Columns)
                    {
                        yield return column;
                    }
                    foreach (var row in table.Rows)
                    {
                        foreach (var cell in row)
                        {
                            yield return cell;
                        }
                    }
                    break;
            }
        }
    }

    private static ReportDocument Single(string text) =>
        new("en", [new("manual", "Manual", [new ReportParagraph(text)])]);

    private sealed class UnreadRows(int count) : IReadOnlyList<IReadOnlyList<string>>
    {
        public int Count => count;
        public IReadOnlyList<string> this[int index] => throw new InvalidOperationException("Rows must be counted first.");
        public IEnumerator<IReadOnlyList<string>> GetEnumerator() => throw new InvalidOperationException("Rows must be counted first.");
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
