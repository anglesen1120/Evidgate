using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Evidgate.Modules.Authoring.Application.Reports.Rendering;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed class ReportDocxRendererTests
{
    private const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string OfficeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private static readonly string[] EmptyNoteParagraphs = ["Test plan", "No test cases.\n  Still empty.  \n"];
    private static readonly string[] NormalizedFormulaParagraphs = ["Test plan", "=SUM(1+1) Ti\u1EBFng Vi\u1EC7t 😀\nkeep"];
    private static readonly string[] HeaderlessCells = ["one", "two", "three", "four"];
    private static readonly string[] PackageParts =
    [
        "[Content_Types].xml", "_rels/.rels", "word/_rels/document.xml.rels", "word/document.xml", "word/styles.xml",
    ];
    private static readonly string[] StyleIds = ["Normal", "Heading1", "Heading2", "TableGrid"];

    [Theory]
    [InlineData("vi", "vi-VN")]
    [InlineData("en", "en-US")]
    public void Render_LocalizedFixture_KeepsSectionAndBlockHeadingOrder(string language, string locale)
    {
        var model = ReportRenderFixtures.Document(language);
        using var package = Open(Render(model));
        var document = Part(package, "word/document.xml");
        Nodes(document, "//w:p[w:pPr/w:pStyle[@w:val='Heading1']]").Select(Text)
            .ShouldBe(model.Sections.Select(section => Stored(section.Title)));
        Nodes(document, "//w:p[w:pPr/w:pStyle[@w:val='Heading2']]").Select(Text)
            .ShouldBe(model.Sections.SelectMany(section => section.Blocks.OfType<ReportHeading>()).Select(block => Stored(block.Text)));
        var languages = Nodes(Part(package, "word/styles.xml"), "//w:lang");
        languages.ShouldNotBeEmpty();
        foreach (var element in languages)
        {
            element.GetAttribute("val", Word).ShouldBe(locale);
        }
    }

    [Theory]
    [InlineData("vi")]
    [InlineData("en")]
    public void Render_FixtureTables_KeepsEveryCellAndRepeatingHeader(string language)
    {
        var model = ReportRenderFixtures.Document(language);
        using var package = Open(Render(model));
        var tables = Nodes(Part(package, "word/document.xml"), "//w:tbl");
        var expected = model.Sections.SelectMany(section => section.Blocks.OfType<ReportTable>()).ToArray();
        tables.Length.ShouldBe(expected.Length);
        tables.ShouldNotBeEmpty();
        for (var index = 0; index < tables.Length; index++)
        {
            var rows = Nodes(tables[index], "w:tr");
            var offset = expected[index].Columns.Count == 0 ? 0 : 1;
            rows.Length.ShouldBe(expected[index].Rows.Count + offset);
            Nodes(tables[index], "w:tblPr/w:tblStyle[@w:val='TableGrid']").Length.ShouldBe(1);
            if (offset == 1)
            {
                Nodes(rows[0], "w:trPr/w:tblHeader").Length.ShouldBe(1);
                Nodes(rows[0], "w:tc").Select(Text).ShouldBe(expected[index].Columns.Select(Stored));
            }
            for (var row = 0; row < expected[index].Rows.Count; row++)
            {
                Nodes(rows[row + offset], "w:tc").Select(Text).ShouldBe(expected[index].Rows[row].Select(Stored));
                Nodes(rows[row + offset], "w:trPr/w:tblHeader").ShouldBeEmpty();
            }
        }
    }

    [Theory]
    [InlineData("vi")]
    [InlineData("en")]
    public void Render_HostileFixture_KeepsLiteralTextAndEscapesInvalidXmlControls(string language)
    {
        using var package = Open(Render(ReportRenderFixtures.Document(language, hostile: true)));
        foreach (var entry in package.Entries)
        {
            Part(package, entry.FullName).DocumentElement.ShouldNotBeNull();
        }
        var paragraphs = Nodes(Part(package, "word/document.xml"), "//w:p").Select(Text).ToArray();
        var joined = string.Join('\n', paragraphs);
        joined.ShouldContain(Stored(ReportRenderFixtures.HostileText));
        joined.ShouldContain("<b>x</b><script>&amp;_x0001__x000B_ Tiếng Việt 😀");
    }

    [Theory]
    [InlineData("_x0041_")]
    [InlineData("_x005F_")]
    [InlineData("x_x0041_y")]
    public void Render_LiteralEscapeLookalike_RoundTripsAsTypedText(string literal)
    {
        using var package = Open(Render(OneSection(new ReportParagraph(literal))));
        var document = Part(package, "word/document.xml");
        Nodes(document, "/w:document/w:body/w:p").Select(Text).ShouldBe(new[] { "Test plan", literal });
        Nodes(document, "//w:t").Select(node => node.InnerText).ShouldContain(literal);
    }

    [Theory]
    [InlineData("\u0000\u0001\u000B\u001F", "_x0000__x0001__x000B__x001F_")]
    [InlineData("\uFFFE\uFFFF", "_xFFFE__xFFFF_")]
    [InlineData("\tTiếng Việt 😀\u0085", "\tTiếng Việt 😀\u0085")]
    public void Render_XmlText_ReplacesOnlyForbiddenCharacters(string text, string expected)
    {
        using var package = Open(Render(OneSection(new ReportParagraph(text))));

        Nodes(Part(package, "word/document.xml"), "//w:t").Select(node => node.InnerText).ShouldContain(expected);
    }

    // Built in code: an attribute argument cannot carry a lone surrogate.
    [Fact]
    public void Render_LoneSurrogates_AreEscapedRatherThanWrittenRaw() =>
        Render_XmlText_ReplacesOnlyForbiddenCharacters("\uD800x\uDC00", "_xD800_x_xDC00_");

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void Render_PinnedSnapshotValues_KeepsStrategyAndEnvironment(string language)
    {
        using var package = Open(Render(ReportRenderFixtures.Document(language)));
        var text = Nodes(Part(package, "word/document.xml"), "//w:t").Select(node => node.InnerText).ToArray();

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
        using var package = Open(Render(ReportDocumentMapper.Map(payload)));
        var text = Nodes(Part(package, "word/document.xml"), "//w:t").Select(node => node.InnerText).ToArray();

        text.ShouldContain(execution.GetProperty("release_decision").GetProperty("note").GetString()!);
        text.ShouldContain(execution.GetProperty("manual").GetProperty("note").GetString()!);
        text.ShouldNotContain("total_cases");
        text.ShouldNotContain("Total cases");
        text.ShouldNotContain("Tổng số ca kiểm thử");
        text.ShouldNotContain("PASS");
    }

    [Fact]
    public void Render_ParagraphOnlySection_PreservesEmptyNoteAndNewlines()
    {
        var model = OneSection(new ReportParagraph("No test cases.\n  Still empty.  \n"));
        using var package = Open(Render(model));
        var document = Part(package, "word/document.xml");
        var paragraphs = Nodes(document, "/w:document/w:body/w:p");
        paragraphs.Select(Text).ShouldBe(EmptyNoteParagraphs);
        Nodes(document, "//w:br").Length.ShouldBe(2);
        Nodes(document, "//w:tbl").ShouldBeEmpty();
        foreach (var text in Nodes(document, "//w:t"))
        {
            text.GetAttribute("space", "http://www.w3.org/XML/1998/namespace").ShouldBe("preserve");
        }
    }

    [Fact]
    public void Render_DecomposedAndFormulaText_ComposesNfcWithoutFormulaNeutralisation()
    {
        var model = OneSection(new ReportParagraph("=SUM(1+1) Tie\u0302\u0301ng Vi\u1EC7t 😀\rkeep"));
        using var package = Open(Render(model));
        Nodes(Part(package, "word/document.xml"), "/w:document/w:body/w:p").Select(Text)
            .ShouldBe(NormalizedFormulaParagraphs);
    }

    [Fact]
    public void Render_EveryTable_IsFollowedByAnEmptyParagraph()
    {
        var model = ReportRenderFixtures.Document("en");
        using var package = Open(Render(model));
        var body = Nodes(Part(package, "word/document.xml"), "/w:document/w:body").Single();
        var children = body.ChildNodes.OfType<XmlElement>().ToArray();
        var tables = children.Where(child => child.LocalName == "tbl").ToArray();
        tables.Length.ShouldBeGreaterThan(1);
        for (var index = 0; index < children.Length; index++)
        {
            if (children[index].LocalName != "tbl")
            {
                continue;
            }

            (index + 1 < children.Length).ShouldBeTrue("a table must not end the body");
            children[index + 1].LocalName.ShouldBe("p");
            Nodes(children[index + 1], ".//w:t | .//w:br").ShouldBeEmpty();
        }
    }

    [Fact]
    public void Render_HeaderlessTable_DoesNotInventHeaderRow()
    {
        var model = OneSection(new ReportTable([], [["one", "two"], ["three", "four"]]));
        using var package = Open(Render(model));
        var document = Part(package, "word/document.xml");
        Nodes(document, "//w:tbl/w:tr").Length.ShouldBe(2);
        Nodes(document, "//w:tblHeader").ShouldBeEmpty();
        Nodes(document, "//w:tc").Select(Text).ShouldBe(HeaderlessCells);
    }

    [Fact]
    public void Render_TableWithColumns_BoldsOnlyTheHeaderRow()
    {
        var model = OneSection(new ReportTable(["A"], [["one"]]));
        using var package = Open(Render(model));
        var document = Part(package, "word/document.xml");

        Nodes(document, "//w:tr[w:trPr/w:tblHeader]//w:r/w:rPr/w:b").Length.ShouldBe(1);
        Nodes(document, "//w:tr[not(w:trPr/w:tblHeader)]//w:r/w:rPr/w:b").ShouldBeEmpty();
    }

    [Fact]
    public void Render_SameDocumentTwice_ProducesIdenticalBytes()
    {
        var model = ReportRenderFixtures.Document("vi", hostile: true);
        Render(model).ShouldBe(Render(model));
    }

    [Fact]
    public void Render_Package_ContainsOnlyInternalDocumentAndStyleParts()
    {
        using var package = Open(Render(ReportRenderFixtures.Document("en", hostile: true)));
        package.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal).ShouldBe(PackageParts);
        var root = Nodes(Part(package, "_rels/.rels"), "/r:Relationships/r:Relationship");
        root.Length.ShouldBe(1);
        root[0].GetAttribute("Type").ShouldBe(OfficeRelationships + "officeDocument");
        root[0].GetAttribute("Target").ShouldBe("word/document.xml");
        var styles = Nodes(Part(package, "word/_rels/document.xml.rels"), "/r:Relationships/r:Relationship");
        styles.Length.ShouldBe(1);
        styles[0].GetAttribute("Type").ShouldBe(OfficeRelationships + "styles");
        styles[0].GetAttribute("Target").ShouldBe("styles.xml");
        foreach (var relationship in root.Concat(styles))
        {
            relationship.HasAttribute("TargetMode").ShouldBeFalse();
        }
        var document = Part(package, "word/document.xml");
        Nodes(document, "//w:fldSimple | //w:instrText | //w:hyperlink").ShouldBeEmpty();
        Nodes(Part(package, "word/styles.xml"), "/w:styles/w:style")
            .Select(style => style.GetAttribute("styleId", Word))
            .ShouldBe(StyleIds);
    }

    [Fact]
    public void Render_TotalRowsAtCapAcrossTables_RendersEveryRow()
    {
        var model = OneSection(new ReportTable(["A"], [["one"]]), new ReportTable(["B"], [["two"]]));
        using var package = Open(Render(model, 2));
        Nodes(Part(package, "word/document.xml"), "//w:tr").Length.ShouldBe(4);
    }

    [Fact]
    public void Render_TotalRowsAboveCapAcrossTables_ThrowsRenderTooLargeBeforeWriting()
    {
        var model = OneSection(new ReportTable(["A"], [["one"]]), new ReportTable(["B"], [["two"]]));
        using var output = new MemoryStream();
        var error = Should.Throw<ReportRenderException>(() =>
            ReportDocxRenderer.Render(model, output, 1, CancellationToken.None));
        error.Code.ShouldBe("render_too_large");
        output.Length.ShouldBe(0);
    }

    [Fact]
    public void Render_CancelledToken_ThrowsBeforeWriting()
    {
        var model = ReportRenderFixtures.Document("en");
        using var output = new MemoryStream();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Should.Throw<OperationCanceledException>(() => ReportDocxRenderer.Render(model, output, cancellation.Token));
        output.Length.ShouldBe(0);
    }

    [Fact]
    public void Render_OutputStream_IsLeftOpen()
    {
        using var output = new MemoryStream();
        ReportDocxRenderer.Render(ReportRenderFixtures.Document("en"), output, CancellationToken.None);
        output.CanWrite.ShouldBeTrue();
        output.Length.ShouldBeGreaterThan(0);
    }

    private static ReportDocument OneSection(params ReportBlock[] blocks) =>
        new("en", [new ReportDocumentSection("test_plan", "Test plan", blocks)]);

    private static byte[] Render(ReportDocument document, int? maxRows = null)
    {
        using var output = new MemoryStream();
        if (maxRows is { } cap)
        {
            ReportDocxRenderer.Render(document, output, cap, CancellationToken.None);
        }
        else
        {
            ReportDocxRenderer.Render(document, output, CancellationToken.None);
        }
        return output.ToArray();
    }

    private static ZipArchive Open(byte[] bytes) => new(new MemoryStream(bytes), ZipArchiveMode.Read);

    private static XmlDocument Part(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name);
        entry.ShouldNotBeNull();
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        document.Load(reader);
        return document;
    }

    private static XmlElement[] Nodes(XmlNode node, string xpath)
    {
        var manager = new XmlNamespaceManager(new NameTable());
        manager.AddNamespace("w", Word);
        manager.AddNamespace("r", Relationships);
        var nodes = node.SelectNodes(xpath, manager);
        nodes.ShouldNotBeNull();
        return nodes.Cast<XmlElement>().ToArray();
    }

    private static string Text(XmlNode node)
    {
        var result = new StringBuilder();
        foreach (var element in Nodes(node, ".//w:t | .//w:br"))
        {
            result.Append(element.LocalName == "br" ? "\n" : element.InnerText);
        }
        return result.ToString();
    }

    private static string Stored(string text) =>
        Regex.Replace(text.Normalize(NormalizationForm.FormC), "\r\n|\r|\n", "\n")
            .Replace("\u0001", "_x0001_", StringComparison.Ordinal).Replace("\u000B", "_x000B_", StringComparison.Ordinal);
}
