using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Evidgate.Modules.Authoring.Application.Import.Formats;
using Evidgate.Modules.Authoring.Application.Reports.Rendering;
using Shouldly;
using UglyToad.PdfPig;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed class ReportRenderBoundaryTests
{
    private static readonly XNamespace Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    [Theory]
    [InlineData("=1+1", true)]
    [InlineData("+1", true)]
    [InlineData("-1", true)]
    [InlineData("@SUM(A1)", true)]
    [InlineData("\t1", true)]
    [InlineData("\r1", true)]
    [InlineData("\n1", true)]
    [InlineData("'=1+1", true)]
    [InlineData("''=1+1", true)]
    [InlineData("＝1+1", false)]
    [InlineData("＋1", false)]
    [InlineData("－1", false)]
    [InlineData("＠A1", false)]
    [InlineData("'＝1+1", false)]
    [InlineData("'hello", false)]
    public void Render_FormulaPrefixesAndFullwidthLookalikes_NeutralisesOnlyAsciiTriggers(string text, bool neutralised)
    {
        var expectedXlsx = neutralised ? "'" + text : text;

        Lines(SheetCellTexts(SingleParagraph(text))).ShouldBe(Lines(["Test plan", expectedXlsx]));
        DocxParagraphText(SingleParagraph(text)).ShouldBe(NormaliseLines(text));
        ImportText.NeutraliseForSpreadsheet(text).ShouldBe(expectedXlsx);
    }

    [Theory]
    [InlineData("\u0000\u0001\u001F")]
    [InlineData("\u000B\u000C")]
    [InlineData("\uFFFE\uFFFF")]
    [InlineData("<b>x</b><script>alert(1)</script>&amp;</t></is></c><f>1</f>")]
    public void Render_ControlsAndMarkup_StayWellFormedInXlsxAndDocx(string text) => AssertWellFormedInXlsxAndDocx(text);

    // Attribute arguments are stored as UTF-8, which replaces a lone surrogate, so these inputs are built in code.
    [Fact]
    public void Render_LoneSurrogates_StayWellFormedInXlsxAndDocx()
    {
        foreach (var text in new[] { "\uD800", "\uDC00", "\uD800\uD800", "\uDC00\uD800" })
        {
            AssertWellFormedInXlsxAndDocx(text);
        }
    }

    private static void AssertWellFormedInXlsxAndDocx(string text)
    {
        var document = SingleParagraph(text);
        using (var stream = RenderXlsx(document))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
        {
            AssertAllPartsLoad(archive, Spreadsheet);
            var cells = LoadPart(archive, "xl/worksheets/sheet1.xml").Descendants(Spreadsheet + "t")
                .Select(node => XlsxFormat.Unescape(node.Value)).ToArray();

            Lines(cells).ShouldBe(Lines(["Test plan", ImportText.NeutraliseForSpreadsheet(text)]));
        }

        using var package = OpenDocx(document);
        AssertAllPartsLoad(package, Word);
        var doc = LoadPart(package, "word/document.xml");
        doc.Descendants().Where(node => node.Name.LocalName is "script" or "fldSimple" or "instrText" or "hyperlink").ShouldBeEmpty();
        DocxBodyParagraph(doc).ShouldBe(NormaliseLines(XlsxFormat.EscapeForbidden(ImportText.Compose(text))));
    }

    [Fact]
    public void Map_BilingualSnapshots_KeepSharedValuesAndSameBlockShape()
    {
        var english = ReportRenderFixtures.Document("en");
        var vietnamese = ReportRenderFixtures.Document("vi");
        english.Sections.Select(section => section.Id).ShouldBe(vietnamese.Sections.Select(section => section.Id));
        english.Sections.Select(section => section.Title).ShouldNotBe(vietnamese.Sections.Select(section => section.Title));
        foreach (var pair in english.Sections.Zip(vietnamese.Sections))
        {
            pair.First.Blocks.Select(BlockShape).ShouldBe(pair.Second.Blocks.Select(BlockShape));
        }

        string[] shared =
        [
            "Authenticate", "REQ-1", "TC-1", "Sign in", "Welcome Ada",
            "PINNED strategy sentinel", "PINNED environment sentinel",
        ];
        var englishText = DocumentText(english).ToList();
        var vietnameseText = DocumentText(vietnamese).ToList();
        foreach (var value in shared)
        {
            englishText.ShouldContain(value);
            vietnameseText.ShouldContain(value);
        }
    }

    [Fact]
    public void Render_HostileUnicodePdf_ProducesWellFormedPdfWithoutControlCharacters()
    {
        using var stream = new MemoryStream();
        ReportPdfRenderer.Render(SingleParagraph("\uD800\uFFFE<tag>&amp;＝1+＠\u0001\u000B"), stream, CancellationToken.None);
        var bytes = stream.ToArray();

        Encoding.ASCII.GetString(bytes[..5]).ShouldBe("%PDF-");
        using var pdf = PdfDocument.Open(bytes);
        var text = string.Join('\n', pdf.GetPages().Select(page => page.Text));
        text.ShouldContain("<tag>");
        text.ShouldContain("&amp;");
        text.Any(character => character < 0x20 && character != '\n').ShouldBeFalse();
    }

    [Theory]
    [InlineData(16_383, true)]
    [InlineData(16_384, false)]
    public void Render_XlsxCellLimit_CountsUtf16UnitsAtLimitAndOneOver(int emojiCount, bool accepted)
    {
        var text = string.Concat(Enumerable.Repeat("😀", emojiCount)) + (accepted ? "a" : string.Empty);

        if (accepted)
        {
            using var stream = RenderXlsx(SingleParagraph(text));
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var cell = LoadPart(archive, "xl/worksheets/sheet1.xml").Descendants(Spreadsheet + "t").Last().Value;
            XlsxFormat.Unescape(cell).Length.ShouldBe(32_767);
        }
        else
        {
            Should.Throw<ReportRenderException>(() => { using var result = RenderXlsx(SingleParagraph(text)); })
                .Code.ShouldBe("render_too_large");
        }
    }

    [Theory]
    [InlineData(32_764, true)]
    [InlineData(32_765, false)]
    public void Render_XlsxNeutralisedCellLimit_CountsTheAddedApostrophe(int length, bool accepted)
    {
        var text = "'=" + new string('x', length);

        if (accepted)
        {
            using var stream = RenderXlsx(SingleParagraph(text));
            stream.Length.ShouldBeGreaterThan(0);
        }
        else
        {
            Should.Throw<ReportRenderException>(() => { using var result = RenderXlsx(SingleParagraph(text)); })
                .Code.ShouldBe("render_too_large");
        }
    }

    [Fact]
    public void Render_SheetNameBoundary_TrimsTo31KeepsWholeSurrogatesAndFallsBack()
    {
        string[] titles = [new('a', 31), new('b', 32), new string('c', 30) + "😀", "'"];
        var document = new ReportDocument("en", titles.Select((title, index) =>
            new ReportDocumentSection($"section_{index}", title, [])).ToArray());
        using var stream = RenderXlsx(document);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var names = LoadPart(archive, "xl/workbook.xml").Descendants(Spreadsheet + "sheet")
            .Select(sheet => (string)sheet.Attribute("name")!).ToArray();

        names.ShouldBe([new string('a', 31), new string('b', 31), new string('c', 30), "section_3"]);
    }

    [Theory]
    [InlineData(ReportPdfRenderer.DefaultMaxRows, true)]
    [InlineData(ReportPdfRenderer.DefaultMaxRows + 1, false)]
    public void Render_PdfTableRowCap_AtLimitRendersAndOneOverRefuses(int rows, bool accepted)
    {
        // Real one-column rows: zero-column rows lay out nothing, so they would not prove layout ran at the cap.
        var document = OneBlock(new ReportTable([], RowCells(rows, "row{0}")));

        if (accepted)
        {
            using var stream = new MemoryStream();
            ReportPdfRenderer.Render(document, stream, CancellationToken.None);
            var bytes = stream.ToArray();
            Encoding.ASCII.GetString(bytes, 0, 5).ShouldBe("%PDF-");
            var text = string.Join('\n', PdfTextPages(bytes));
            text.ShouldContain($"row{rows}");
        }
        else
        {
            using var stream = new MemoryStream();
            var error = Should.Throw<ReportPdfLimitException>(() => ReportPdfRenderer.Render(document, stream, CancellationToken.None));
            error.Reason.ShouldBe("pdf_rows");
            error.Limit.ShouldBe(ReportPdfRenderer.DefaultMaxRows);
            error.Actual.ShouldBe(ReportPdfRenderer.DefaultMaxRows + 1);
            stream.Length.ShouldBe(0);
        }
    }

    private static List<string> PdfTextPages(byte[] bytes)
    {
        using var pdf = PdfDocument.Open(bytes);
        return pdf.GetPages().Select(page => page.Text).ToList();
    }

    [Fact]
    public void Render_PdfTableHeaderRow_CountsTowardTheRowCap()
    {
        var rows = Enumerable.Range(1, ReportPdfRenderer.DefaultMaxRows - 1)
            .Select<int, IReadOnlyList<string>>(i => [$"TC-{i:D4}", "title"])
            .ToList();
        var document = OneBlock(new ReportTable(["ID", "Title"], rows));

        using var stream = new MemoryStream();
        ReportPdfRenderer.Render(document, stream, CancellationToken.None);
        Encoding.ASCII.GetString(stream.ToArray(), 0, 5).ShouldBe("%PDF-");
    }

    [Fact]
    public void Render_PdfTableAtRowCapWithHeader_IsRefused()
    {
        var rows = Enumerable.Range(1, ReportPdfRenderer.DefaultMaxRows)
            .Select<int, IReadOnlyList<string>>(i => [$"TC-{i:D4}", "title"])
            .ToList();
        var document = OneBlock(new ReportTable(["ID", "Title"], rows));

        using var stream = new MemoryStream();
        var error = Should.Throw<ReportPdfLimitException>(() => ReportPdfRenderer.Render(document, stream, CancellationToken.None));
        error.Reason.ShouldBe("pdf_rows");
        error.Actual.ShouldBe(ReportPdfRenderer.DefaultMaxRows + 1);
        stream.Length.ShouldBe(0);
    }

    [Theory]
    [InlineData(200_000, true)]
    [InlineData(200_001, false)]
    public void Render_DocxDefaultRowCap_AtLimitRendersAndOneOverRefuses(int rows, bool accepted)
    {
        var document = OneBlock(new ReportTable([], EmptyRows(rows)));

        if (accepted)
        {
            using var stream = new MemoryStream();
            ReportDocxRenderer.Render(document, stream, CancellationToken.None);
            stream.Length.ShouldBeGreaterThan(0);
            using var archive = new ZipArchive(new MemoryStream(stream.ToArray()), ZipArchiveMode.Read);
            archive.GetEntry("word/document.xml").ShouldNotBeNull();
        }
        else
        {
            using var stream = new MemoryStream();
            Should.Throw<ReportRenderException>(() => ReportDocxRenderer.Render(document, stream, CancellationToken.None))
                .Code.ShouldBe("render_too_large");
            stream.Length.ShouldBe(0);
        }
    }

    private static ReportDocument SingleParagraph(string text) =>
        OneBlock(new ReportParagraph(text));

    private static ReportDocument OneBlock(ReportBlock block) =>
        new("en", [new ReportDocumentSection("test_plan", "Test plan", [block])]);

    private static List<IReadOnlyList<string>> EmptyRows(int count) =>
        Enumerable.Repeat<IReadOnlyList<string>>(Array.Empty<string>(), count).ToList();

    private static List<IReadOnlyList<string>> RowCells(int count, string format) =>
        Enumerable.Range(1, count).Select<int, IReadOnlyList<string>>(i => [string.Format(CultureInfo.InvariantCulture, format, i)]).ToList();

    private static string[] SheetCellTexts(ReportDocument document)
    {
        using var stream = RenderXlsx(document);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        return LoadPart(archive, "xl/worksheets/sheet1.xml").Descendants(Spreadsheet + "t")
            .Select(node => XlsxFormat.Unescape(node.Value)).ToArray();
    }

    private static string DocxParagraphText(ReportDocument document)
    {
        using var package = OpenDocx(document);
        return DocxBodyParagraph(LoadPart(package, "word/document.xml"));
    }

    private static string DocxBodyParagraph(XDocument document)
    {
        var paragraph = document.Root!.Element(Word + "body")!.Elements(Word + "p").ElementAt(1);
        return string.Concat(paragraph.Descendants().Select(node => node.Name == Word + "br"
            ? "\n"
            : node.Name == Word + "t" ? node.Value : string.Empty));
    }

    private static MemoryStream RenderXlsx(ReportDocument document)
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

    private static ZipArchive OpenDocx(ReportDocument document)
    {
        var output = new MemoryStream();
        ReportDocxRenderer.Render(document, output, CancellationToken.None);
        output.Position = 0;
        return new ZipArchive(output, ZipArchiveMode.Read);
    }

    private static XDocument LoadPart(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name).ShouldNotBeNull();
        using var stream = entry.Open();
        return LoadXml(stream);
    }

    private static XDocument LoadXml(Stream stream)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader);
    }

    private static void AssertAllPartsLoad(ZipArchive archive, XNamespace elementNamespace)
    {
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.Open();
            var document = LoadXml(stream);
            document.Descendants(elementNamespace + "f").ShouldBeEmpty();
            document.Descendants().Where(node => node.Name.LocalName == "script").ShouldBeEmpty();
        }
    }

    private static string BlockShape(ReportBlock block) => block is ReportTable table
        ? $"table:{table.Columns.Count}:{table.Rows.Count}:{string.Join(',', table.Rows.Select(row => row.Count))}"
        : block.GetType().Name;

    private static IEnumerable<string> DocumentText(ReportDocument document)
    {
        foreach (var section in document.Sections)
        {
            yield return section.Title;
            foreach (var block in section.Blocks)
            {
                if (block is ReportHeading heading)
                {
                    yield return heading.Text;
                }
                else if (block is ReportParagraph paragraph)
                {
                    yield return paragraph.Text;
                }
                else if (block is ReportTable table)
                {
                    foreach (var column in table.Columns)
                    {
                        yield return column;
                    }

                    foreach (var cell in table.Rows.SelectMany(row => row))
                    {
                        yield return cell;
                    }
                }
            }
        }
    }

    private static string NormaliseLines(string value) => value.Replace("\r\n", "\n").Replace('\r', '\n');

    private static string[] Lines(IEnumerable<string> values) => values.Select(NormaliseLines).ToArray();
}
