using System.Text;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Reports.Rendering;
using Microsoft.AspNetCore.Http;
using Shouldly;
using UglyToad.PdfPig;
using Xunit;

namespace Tenancy.IntegrationTests;

[Collection(ReportPdfRenderGateTests.Name)]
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
        text.ShouldContain(Squash("Kế hoạch kiểm thử"));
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
    public void Render_PageCountAboveCap_ThrowsPdfPageLimit()
    {
        var document = LongTable(LongTableRows);
        var pages = PageCount(Render(document));
        var error = Should.Throw<ReportPdfLimitException>(() => Render(document, pages - 1));
        error.Reason.ShouldBe("pdf_pages");
        error.Limit.ShouldBe(pages - 1);
        error.Actual.ShouldBe(pages);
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
    public void Render_RowsAboveCap_ThrowsPdfRowLimitBeforeLayout()
    {
        using var stream = new MemoryStream();
        var document = OneSection(
            new ReportTable(["ID", "Title"], LongRows(ReportPdfRenderer.DefaultMaxRows + 1)),
            new UnknownBlock());
        var error = Should.Throw<ReportPdfLimitException>(() =>
            ReportPdfRenderer.Render(document, stream, CancellationToken.None));
        error.Reason.ShouldBe("pdf_rows");
        error.Limit.ShouldBe(ReportPdfRenderer.DefaultMaxRows);
        error.Actual.ShouldBe(ReportPdfRenderer.DefaultMaxRows + 1);
        stream.Length.ShouldBe(0);
    }

    [Fact]
    public void Render_CharactersAboveCap_ThrowsPdfCharacterLimitBeforeLayout()
    {
        var text = new string('a', ReportPdfRenderer.DefaultMaxCharacters + 1);
        using var stream = new MemoryStream();
        // A layout-first path would reject the unknown trailing block; the length limit must be refused first.
        var document = OneSection(new ReportParagraph(text), new UnknownBlock());
        var error = Should.Throw<ReportPdfLimitException>(() =>
            ReportPdfRenderer.Render(document, stream, CancellationToken.None));
        error.Reason.ShouldBe("pdf_characters");
        error.Limit.ShouldBe(ReportPdfRenderer.DefaultMaxCharacters);
        // The section title is measured before the paragraph: nine characters, then the paragraph's over-cap text.
        error.Actual.ShouldBe(ReportPdfRenderer.DefaultMaxCharacters + 10);
        stream.Length.ShouldBe(0);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void Render_CharactersOutsideTheFont_ShowsMarkersAndOneNoticeInTheReportLanguage(string language)
    {
        var document = new ReportDocument(language,
        [
            new ReportDocumentSection("test_plan", "→", [
                new ReportHeading("✓"),
                new ReportParagraph("Ж"),
                new ReportTable(["中"], [["😀"]]),
            ]),
        ]);

        var text = Squash(Extract(Render(document)));
        foreach (var marker in new[] { "[U+2192]", "[U+2713]", "[U+0416]", "[U+4E2D]", "[U+1F600]" })
        {
            text.ShouldContain(marker);
        }

        var notice = Squash(ReportPdfText.MarkerNotice(language));
        text.Split(notice).Length.ShouldBe(2);
    }

    [Fact]
    public void Render_ComposedAndDecomposedVietnamese_ProduceNoMarkerAndNoNotice()
    {
        const string composed = "Kế hoạch kiểm thử tiếng Việt";
        var decomposed = composed.Normalize(NormalizationForm.FormD);
        decomposed.ShouldNotBe(composed);

        var text = Squash(Extract(Render(OneSection(new ReportParagraph(composed), new ReportParagraph(decomposed)))));
        text.ShouldContain(Squash(composed));
        text.ShouldNotContain("[U+");
        text.ShouldNotContain(Squash(ReportPdfText.MarkerNotice("en")));
    }

    [Fact]
    public void Render_ManyNewlineOnlyCells_OverLineBudgetRefusedBeforeLayout()
    {
        var rows = Enumerable.Range(0, 11).Select<int, IReadOnlyList<string>>(_ => [new string('\n', 4000)]).ToList();
        var document = OneSection(new ReportTable(["Data"], rows), new UnknownBlock());
        using var stream = new MemoryStream();

        var error = Should.Throw<ReportPdfLimitException>(() =>
            ReportPdfRenderer.Render(document, stream, CancellationToken.None));
        error.Reason.ShouldBe("pdf_lines");
        error.Limit.ShouldBe(ReportPdfRenderer.DefaultMaxLines);
        error.Actual.ShouldBeGreaterThan(ReportPdfRenderer.DefaultMaxLines);
        stream.Length.ShouldBe(0);
    }

    [Fact]
    public void Render_AllWRun_AllLetterPositionsStayInsidePages()
    {
        const int count = 600;
        var bytes = Render(OneSection(new ReportParagraph(new string('W', count))));
        using var pdf = PdfDocument.Open(bytes);
        var letters = pdf.GetPages().SelectMany(page => page.Letters.Select(letter => (Page: page, Letter: letter))).ToList();
        letters.Count(item => item.Letter.Value == "W").ShouldBeGreaterThanOrEqualTo(count);
        foreach (var (page, letter) in letters)
        {
            letter.BoundingBox.Left.ShouldBeGreaterThanOrEqualTo(0);
            letter.BoundingBox.Right.ShouldBeLessThanOrEqualTo(page.Width);
            letter.BoundingBox.Bottom.ShouldBeGreaterThanOrEqualTo(0);
        }
    }

    [Fact]
    public async Task Gate_WhileHeld_ReturnsBusyFailureWithoutRunning()
    {
        using var held = ReportPdfRenderGate.TryEnter().ShouldNotBeNull();
        var ran = false;

        var result = await ReportPdfRenderGate.RunAsync(
            () =>
            {
                ran = true;
                return ValueTask.FromResult(Result.Success<IResult>(Results.Ok()));
            },
            () => new Error(ApiErrorCode.RateLimited, "another PDF report is rendering", 429, Retryable: true));

        ran.ShouldBeFalse();
        result.Error!.Code.ShouldBe(ApiErrorCode.RateLimited);
        result.Error.Status.ShouldBe(429);
        result.Error.Retryable.ShouldBeTrue();
    }

    [Fact]
    public async Task Gate_ReleasedAfterFailureAndCancellation()
    {
        var failed = await ReportPdfRenderGate.RunAsync(
            () => ValueTask.FromResult(Result.Failure<IResult>(new Error(ApiErrorCode.ReportPdfLimitExceeded, "limit", 422))),
            () => new Error(ApiErrorCode.RateLimited, "busy", 429, Retryable: true));
        failed.Error!.Code.ShouldBe(ApiErrorCode.ReportPdfLimitExceeded);
        using (ReportPdfRenderGate.TryEnter().ShouldNotBeNull())
        {
        }

        await Should.ThrowAsync<OperationCanceledException>(async () => await ReportPdfRenderGate.RunAsync(
            async () =>
            {
                await Task.Yield();
                throw new OperationCanceledException();
            },
            () => new Error(ApiErrorCode.RateLimited, "busy", 429, Retryable: true)));
        using (ReportPdfRenderGate.TryEnter().ShouldNotBeNull())
        {
        }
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
    public void Render_SixColumnTable_KeepsRequirementsAndUncoveredWhole()
    {
        var cells = new[] { "1", "Requirements", "Uncovered", "Total", "Passed", "Failed" };
        var headers = new[] { "A", "Requirements", "Uncovered", "Total", "Passed", "Failed" };
        var bytes = Render(OneSection(new ReportTable(headers, [cells])));
        using var pdf = PdfDocument.Open(bytes);
        var words = pdf.GetPages().SelectMany(page => page.GetWords()).Select(word => word.Text).ToList();

        words.ShouldContain("Requirements");
        words.ShouldContain("Uncovered");
        words.ShouldNotContain("Requirem");
        words.ShouldNotContain("Uncovere");
        AssertLettersInsidePages(bytes);
    }

    [Fact]
    public void Prepare_StopsExpandingOnceTheRemainingCharacterBudgetIsExceeded()
    {
        var prepared = ReportPdfText.Prepare(new string('Ж', 1_000), out var usedMarker, maxLength: 1_000);

        usedMarker.ShouldBeTrue();
        prepared.Length.ShouldBeGreaterThan(1_000);
        // Each uncovered code point would become an eight-character marker; stopping early keeps it near the budget.
        prepared.Length.ShouldBeLessThan(2_000);
        ReportPdfText.Prepare("abcd", out _, maxLength: 3).ShouldBe("abcd");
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

    // A block no renderer knows: only reached if measure ran to the end instead of refusing the report first.
    private sealed record UnknownBlock() : ReportBlock;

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

    // PdfPig joins letters without the PDF's word spacing, so expected and extracted text are compared with all
    // whitespace removed: a heading's spaces never appear in the extracted page text.
    private static string Squash(string text) => new(text.Where(character => !char.IsWhiteSpace(character)).ToArray());
}
