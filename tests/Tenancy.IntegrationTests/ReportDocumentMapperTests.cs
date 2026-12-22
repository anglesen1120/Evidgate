using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Authoring.Application.Reports.Rendering;
using Evidgate.Modules.Authoring.Application.Reports.Sections;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The snapshot-to-document mapper: a valid snapshot maps every section in order, a snapshot it cannot read is refused with a stable code, and free text reaches the document byte-identical.</summary>
public sealed class ReportDocumentMapperTests
{
    private static readonly string[] SectionOrder =
    [
        ReportSectionIds.TestPlan, ReportSectionIds.TestCases, ReportSectionIds.Traceability, ReportSectionIds.Execution,
    ];

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void Map_ValidSnapshot_MapsAllFourSectionsInOrderWithTitlesAndHeadings(string language)
    {
        var document = ReportRenderFixtures.Document(language);

        document.Language.ShouldBe(language);
        document.Sections.Select(section => section.Id).ShouldBe(SectionOrder);
        foreach (var section in document.Sections)
        {
            section.Title.ShouldNotBeNullOrWhiteSpace();
            section.Blocks[0].ShouldBeOfType<ReportHeading>();
        }
    }

    [Fact]
    public void Map_HostileText_PassesThroughByteIdentical()
    {
        var document = ReportRenderFixtures.Document("en", hostile: true);

        AllText(document).ShouldContain(ReportRenderFixtures.HostileText);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void Map_PinnedStrategyAndEnvironment_RetainsSnapshotValues(string language)
    {
        var text = AllText(ReportRenderFixtures.Document(language)).ToArray();

        text.ShouldContain("PINNED strategy sentinel");
        text.ShouldContain("PINNED environment sentinel");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void Map_AbsentExecution_KeepsNotesWithoutInventingResults(string language)
    {
        var payload = ReportRenderFixtures.Payload(language, execution: false);
        var execution = payload.GetProperty("sections").EnumerateArray()
            .Single(section => section.GetProperty("id").GetString() == ReportSectionIds.Execution).GetProperty("data");
        var text = AllText(ReportDocumentMapper.Map(payload)).ToArray();

        text.ShouldContain(execution.GetProperty("release_decision").GetProperty("note").GetString()!);
        text.ShouldContain(execution.GetProperty("manual").GetProperty("note").GetString()!);
        text.ShouldNotContain("total_cases");
        text.ShouldNotContain("Total cases");
        text.ShouldNotContain("Tổng số ca kiểm thử");
        text.ShouldNotContain("PASS");
    }

    [Theory]
    [InlineData("en", "Checklist items")]
    [InlineData("vi", "Mục checklist")]
    public void Map_ItemOnlyRequirementLink_KeepsPinnedTargetTitle(string language, string itemHeader)
    {
        var source = ReportSectionFixture.Source(language);
        var itemId = ReportSectionFixture.Id(30);
        source = source with
        {
            Items = [.. source.Items, new ReportItem(itemId, ReportSectionFixture.Feature, "Pinned item without cases", "", "high", "approved")],
            Links = [new ReportLink(ReportSectionFixture.Id(31), ReportSectionFixture.Covered, ReportSectionFixture.CurrentVersion, 2, itemId, null)],
        };
        var section = ReportDocumentMapper.Map(ReportRenderFixtures.Payload(source)).Sections
            .Single(section => section.Id == ReportSectionIds.Traceability);
        var table = section.Blocks.OfType<ReportTable>().Single(table => table.Columns.Contains(itemHeader));
        var row = table.Rows.Single(row => row[0] == "REQ-1");

        row[1].ShouldBe("covered");
        row[table.Columns.ToList().IndexOf(itemHeader)].ShouldBe("Pinned item without cases");
    }

    [Theory]
    [InlineData("en", "Total cases")]
    [InlineData("vi", "Tổng số ca kiểm thử")]
    public void Map_ManualCounts_LocalizesHeaderlessTotalLabel(string language, string expectedLabel)
    {
        var execution = ReportRenderFixtures.Document(language).Sections.Single(section => section.Id == ReportSectionIds.Execution);
        var table = execution.Blocks.OfType<ReportTable>().Single(table => table.Columns.Count == 0);

        table.Rows[0].ShouldBe(new[] { expectedLabel, "3" });
        table.Rows.Select(row => row[0]).ShouldNotContain("total_cases");
    }

    [Fact]
    public void Map_UnsupportedSchemaVersion_ThrowsUnsupportedSchema()
    {
        var payload = Edit(root => root["schema_version"] = TestReportLimits.SchemaVersion + 1);

        var error = Should.Throw<ReportRenderException>(() => ReportDocumentMapper.Map(payload));

        error.Code.ShouldBe("unsupported_schema");
    }

    [Theory]
    [InlineData("\"1\"")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("1.5")]
    public void Map_NonIntegerSchemaVersion_ThrowsMalformedPayload(string rawValue)
    {
        var payload = Edit(root => root["schema_version"] = JsonNode.Parse(rawValue));

        var error = Should.Throw<ReportRenderException>(() => ReportDocumentMapper.Map(payload));

        error.Code.ShouldBe("malformed_payload");
    }

    [Fact]
    public void Map_UnknownSectionId_ThrowsUnknownSection()
    {
        var payload = Edit(root => root["sections"]!.AsArray().Add(JsonNode.Parse("""{"id":"bogus","data":{}}""")));

        var error = Should.Throw<ReportRenderException>(() => ReportDocumentMapper.Map(payload));

        error.Code.ShouldBe("unknown_section");
    }

    [Fact]
    public void Map_MissingSectionsArray_ThrowsMalformedPayload()
    {
        var payload = Edit(root => root.Remove("sections"));

        var error = Should.Throw<ReportRenderException>(() => ReportDocumentMapper.Map(payload));

        error.Code.ShouldBe("malformed_payload");
    }

    [Fact]
    public void Map_UnsupportedLanguage_ThrowsMalformedPayload()
    {
        var payload = Edit(root => root["language"] = "fr");

        var error = Should.Throw<ReportRenderException>(() => ReportDocumentMapper.Map(payload));

        error.Code.ShouldBe("malformed_payload");
    }

    [Fact]
    public void Map_UnknownReleaseDecisionState_ThrowsMalformedPayload()
    {
        var payload = Edit(root => SectionData(root, ReportSectionIds.Execution)["release_decision"]!["state"] = "bogus");

        var error = Should.Throw<ReportRenderException>(() => ReportDocumentMapper.Map(payload));

        error.Code.ShouldBe("malformed_payload");
    }

    [Fact]
    public void Map_ColumnHeaders_AreLocalizedAndNeverRawSnakeCaseKeys()
    {
        var english = Headers(ReportRenderFixtures.Document("en"));
        var vietnamese = Headers(ReportRenderFixtures.Document("vi"));

        foreach (var header in english.Concat(vietnamese))
        {
            Regex.IsMatch(header, "^[a-z]+(_[a-z]+)+$").ShouldBeFalse(header);
        }
    }

    [Fact]
    public void Map_ColumnHeaders_VietnameseNeverShowsAnEnglishTableLabel()
    {
        var englishLabels = ReportColumnLabels.Keys.Select(key => ReportColumnLabels.Header("en", key)).ToList();

        Headers(ReportRenderFixtures.Document("vi")).Where(header => englishLabels.Contains(header)).ShouldBeEmpty();
    }

    [Fact]
    public void ColumnLabels_VietnameseDiffersFromEnglishForEveryKey()
    {
        ReportColumnLabels.Keys.ShouldContain("total_cases");
        foreach (var key in ReportColumnLabels.Keys)
        {
            ReportColumnLabels.Header("vi", key).ShouldNotBe(ReportColumnLabels.Header("en", key), key);
        }
    }

    private static JsonElement Edit(Action<JsonObject> edit)
    {
        var root = JsonNode.Parse(ReportRenderFixtures.Payload("en").GetRawText())!.AsObject();
        edit(root);
        return JsonSerializer.SerializeToElement(root);
    }

    private static List<string> Headers(ReportDocument document) =>
        document.Sections.SelectMany(section => section.Blocks).OfType<ReportTable>().SelectMany(table => table.Columns).ToList();

    private static JsonObject SectionData(JsonObject root, string id) =>
        root["sections"]!.AsArray()
            .Select(node => node!.AsObject())
            .First(section => section["id"]!.GetValue<string>() == id)["data"]!
            .AsObject();

    private static IEnumerable<string> AllText(ReportDocument document)
    {
        foreach (var section in document.Sections)
        {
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
                        foreach (var text in table.Columns.Concat(table.Rows.SelectMany(row => row)))
                        {
                            yield return text;
                        }

                        break;
                }
            }
        }
    }
}
