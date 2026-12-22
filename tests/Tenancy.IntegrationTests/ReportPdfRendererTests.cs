using System.Text;
using Evidgate.Modules.Authoring.Application.Reports.Rendering;
using Shouldly;
using UglyToad.PdfPig;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed class ReportPdfRendererTests
{
    private const int LongTableRows = 300;

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void Render_Fixture_WritesPdfWithEverySectionTitle(string language)
    {
        var document = ReportRenderFixtures.Document(language);
        var bytes = Render(document);
        Encoding.ASCII.GetString(bytes[..5]).ShouldBe("%PDF-");
        var text = Squash(Extract(bytes));
        foreach (var section in document.Sections)
        {
            text.ShouldContain(Squash(section.Title));
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void Render_FixtureExtendedPastOnePage_KeepsEveryRowAndDecisionReason(string language)
    {
        var fixture = ReportRenderFixtures.Document(language);
        var extra = new ReportDocumentSection("extra_rows", "Extra rows", [new ReportTable(["ID", "Title"], LongRows(LongTableRows))]);
        var bytes = Render(fixture with { Sections = [.. fixture.Sections, extra] });
        PageCount(bytes).ShouldBeGreaterThan(1);
        var text = Squash(Extract(bytes));
        text.ShouldContain("manual_evidence_missing");
        var missing = Enumerable.Range(1, LongTableRows).Select(i => $"TC-{i:D4}").Where(id => !text.Contains(id)).ToList();
        missing.ShouldBeEmpty();
    }

    [Fact]
    public void Render_VietnameseHeading_KeepsDiacritics()
    {
        var text = Squash(Extract(Render(OneSection(new ReportHeading("Kế hoạch kiểm thử")))));
        text.ShouldContain("Kế hoạch kiểm thử");
    }

    [Fact]
    public void Render_LongTable_SpansPagesAndKeepsEveryRow()
    {
        var bytes = Render(LongTable(LongTableRows));
        PageCount(bytes).ShouldBeGreaterThan(1);
        var text = Squash(Extract(bytes));
        var missing = Enumerable.Range(1, LongTableRows).Select(i => $"TC-{i:D4}").Where(id => !text.Contains(id)).ToList();
        missing.ShouldBeEmpty();
    }

    [Fact]
    public void Render_HostileFixture_RendersTextWithoutControlCharacters()
    {
        var text = Extract(Render(ReportRenderFixtures.Document("en", hostile: true)));
        text.ShouldContain("<script>");
        text.ShouldContain("&amp;");
        text.Any(character => character < 0x20 && character != '\n').ShouldBeFalse();
    }

    [Fact]
    public void Render_PageCountAtCap_Renders()
    {
        var document = LongTable(LongTableRows);
        var pages = PageCount(Render(document));
        Render(document, pages).ShouldNotBeEmpty();
    }

    [Fact]
    public void Render_PageCountAboveCap_ThrowsRenderTooLarge()
    {
        var document = LongTable(LongTableRows);
        var pages = PageCount(Render(document));
        var error = Should.Throw<ReportRenderException>(() => Render(document, pages - 1));
        error.Code.ShouldBe("render_too_large");
    }

    [Fact]
    public void Render_RowWithWrongCellCount_ThrowsMalformedPayload()
    {
        var document = OneSection(new ReportTable(["ID", "Title"], [["TC-1"]]));
        var error = Should.Throw<ReportRenderException>(() => Render(document));
        error.Code.ShouldBe("malformed_payload");
    }

    [Fact]
    public void Render_CancelledToken_ThrowsOperationCanceled()
    {
        using var stream = new MemoryStream();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Should.Throw<OperationCanceledException>(() =>
            ReportPdfRenderer.Render(ReportRenderFixtures.Document("en"), stream, cancellation.Token));
    }

    [Fact]
    public void Render_UnbreakableLongWord_Renders()
    {
        var bytes = Render(OneSection(new ReportParagraph(new string('W', 600))));
        Encoding.ASCII.GetString(bytes[..5]).ShouldBe("%PDF-");
    }

    [Fact]
    public void Render_RowsAboveCap_ThrowsRenderTooLarge()
    {
        var error = Should.Throw<ReportRenderException>(() => Render(LongTable(ReportPdfRenderer.DefaultMaxRows + 1)));
        error.Code.ShouldBe("render_too_large");
    }

    [Fact]
    public void Render_CharactersAboveCap_ThrowsRenderTooLarge()
    {
        var text = new string('a', ReportPdfRenderer.DefaultMaxCharacters + 1);
        var error = Should.Throw<ReportRenderException>(() => Render(OneSection(new ReportParagraph(text))));
        error.Code.ShouldBe("render_too_large");
    }

    [Fact]
    public void Render_CellTallerThanAPage_KeepsEveryWordOnThePage()
    {
        var words = Enumerable.Range(1, 1500).Select(i => $"w{i:D4}").ToList();
        var bytes = Render(OneSection(new ReportTable(["ID", "Title", "Data", "Expected"], [["TC-1", "t", string.Join(' ', words), "e"]])));
        PageCount(bytes).ShouldBeGreaterThan(1);
        var text = Extract(bytes);
        words.Where(word => !text.Contains(word, StringComparison.Ordinal)).ShouldBeEmpty();
        AssertLettersInsidePages(bytes);
    }

    [Fact]
    public void Render_UnbreakableWordInNarrowColumn_StaysOnThePage()
    {
        var bytes = Render(OneSection(new ReportTable(["ID", "Title", "Data", "Expected"], [["a", "b", "c", new string('x', 600)]])));
        Extract(bytes).Count(character => character == 'x').ShouldBeGreaterThanOrEqualTo(600);
        AssertLettersInsidePages(bytes);
    }

    [Fact]
    public void Render_OutputStream_IsLeftOpen()
    {
        using var stream = new MemoryStream();
        ReportPdfRenderer.Render(ReportRenderFixtures.Document("en"), stream, CancellationToken.None);
        stream.CanWrite.ShouldBeTrue();
        stream.Length.ShouldBeGreaterThan(0);
    }

    private static byte[] Render(ReportDocument document, int? maxPages = null)
    {
        using var stream = new MemoryStream();
        if (maxPages is { } cap)
        {
            ReportPdfRenderer.Render(document, stream, cap, CancellationToken.None);
        }
        else
        {
            ReportPdfRenderer.Render(document, stream, CancellationToken.None);
        }

        return stream.ToArray();
    }

    private static void AssertLettersInsidePages(byte[] bytes)
    {
        using var pdf = PdfDocument.Open(bytes);
        foreach (var page in pdf.GetPages())
        {
            page.Letters.ShouldAllBe(letter => letter.BoundingBox.Bottom >= 0
                && letter.BoundingBox.Left >= 0
                && letter.BoundingBox.Right <= page.Width);
        }
    }

    private static ReportDocument OneSection(params ReportBlock[] blocks) =>
        new("en", [new ReportDocumentSection("test_plan", "Test plan", blocks)]);

    private static List<IReadOnlyList<string>> LongRows(int rows) =>
        Enumerable.Range(1, rows)
            .Select<int, IReadOnlyList<string>>(i => [$"TC-{i:D4}", $"Case title {i}"])
            .ToList();

    private static ReportDocument LongTable(int rows) =>
        OneSection(new ReportTable(["ID", "Title"], LongRows(rows)));

    private static string Extract(byte[] bytes)
    {
        using var pdf = PdfDocument.Open(bytes);
        return string.Join('\n', pdf.GetPages().Select(page => page.Text));
    }

    private static int PageCount(byte[] bytes)
    {
        using var pdf = PdfDocument.Open(bytes);
        return pdf.NumberOfPages;
    }

    private static string Squash(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
