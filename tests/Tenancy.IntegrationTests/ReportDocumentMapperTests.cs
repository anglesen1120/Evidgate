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
            section.Blocks.ShouldNotBeEmpty();
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void Map_SectionTitle_IsNotRepeatedAsBlockHeading(string language)
    {
        var document = ReportRenderFixtures.Document(language);

        foreach (var section in document.Sections)
        {
            section.Blocks.OfType<ReportHeading>().Select(heading => heading.Text).ShouldNotContain(section.Title);
        }
    }

    [Fact]
    public void Map_RequirementCells_ShowRefAndTitleWithVersion()
    {
        var document = ReportRenderFixtures.Document("en");
        var cases = document.Sections.Single(section => section.Id == ReportSectionIds.TestCases);
        var requirementRows = cases.Blocks.OfType<ReportTable>()
            .Where(table => table.Columns.Count == 2)
            .SelectMany(table => table.Rows)
            .ToList();
        var traceability = document.Sections.Single(section => section.Id == ReportSectionIds.Traceability);
        var traceabilityRows = traceability.Blocks.OfType<ReportTable>()
            .Where(table => table.Columns.Count > 2 && table.Columns[0] == "Requirements" && table.Columns.Contains("Status"))
            .SelectMany(table => table.Rows)
            .ToList();

        requirementRows.Single(row => row[0] == "REQ-1 Authenticate")[1].ShouldBe("2");
        traceabilityRows.Single(row => row[0] == "REQ-1 Authenticate")[1].ShouldBe("2");
        traceabilityRows.Single(row => row[0] == "Recover")[0].ShouldBe("Recover");
    }

    [Theory]
    [InlineData("en", "Version", "Current version")]
    [InlineData("vi", "Phiên bản", "Phiên bản hiện tại")]
    public void Map_StaleRequirementTable_SaysCurrentVersionWhileLinkedTableSaysVersion(string language, string version, string currentVersion)
    {
        var cases = ReportRenderFixtures.Document(language).Sections.Single(section => section.Id == ReportSectionIds.TestCases);
        var tables = cases.Blocks.OfType<ReportTable>().Where(table => table.Columns.Count == 2).ToList();

        var linked = tables.Single(table => table.Rows.Any(row => row.Count == 2 && row[0] == "REQ-1 Authenticate"));
        var stale = tables.Single(table => table.Rows.Any(row => row.Count == 2 && row[0] == "Recover"));

        linked.Columns[1].ShouldBe(version);
        linked.Rows.Single(row => row[0] == "REQ-1 Authenticate")[1].ShouldBe("2");
        stale.Columns[1].ShouldBe(currentVersion);
        stale.Rows.Single(row => row[0] == "Recover")[1].ShouldBe("2");
    }

    [Fact]
    public void Map_JoinedRequirementCells_ShowRefOnlyAndFallBackToTitle()
    {
        var traceability = Traceability(ReportRenderFixtures.Payload(ReportSectionFixture.Source()));
        var caseTable = traceability.Blocks.OfType<ReportTable>()
            .Single(table => table.Columns.Contains("Status") && table.Columns.Contains("Requirements") && table.Columns.Contains("Stale requirements"));
        var requirementColumn = caseTable.Columns.ToList().IndexOf("Requirements");
        var staleColumn = caseTable.Columns.ToList().IndexOf("Stale requirements");

        caseTable.Rows.Single(row => row[0].StartsWith("TC-1", StringComparison.Ordinal))[requirementColumn].ShouldBe("REQ-1");
        caseTable.Rows.Single(row => row[0].StartsWith("TC-2", StringComparison.Ordinal))[staleColumn].ShouldBe("Recover");

        var manyStale = Traceability(ReportRenderFixtures.Payload(ReportSectionFixture.SourceWithManyStaleLinks()));
        var staleLinks = manyStale.Blocks.OfType<ReportTable>().Single(table => table.Columns.Count == 5);
        staleLinks.Rows.Select(row => row[0]).ShouldContain("REQ-1");
        staleLinks.Rows.Select(row => row[0]).ShouldContain("Recover");
        staleLinks.Rows.SelectMany(row => row).ShouldNotContain("REQ-1 Authenticate");
        var staleCaseTable = manyStale.Blocks.OfType<ReportTable>()
            .Single(table => table.Columns.Contains("Status") && table.Columns.Contains("Stale requirements"));
        staleCaseTable.Rows.SelectMany(row => row).ShouldNotContain("REQ-1 Authenticate");
        staleCaseTable.Rows.Select(row => row[3]).ShouldContain(cell => cell.Contains("REQ-1", StringComparison.Ordinal));
    }

    private static ReportDocumentSection Traceability(JsonElement payload) =>
        ReportDocumentMapper.Map(payload).Sections.Single(section => section.Id == ReportSectionIds.Traceability);

    [Theory]
    [InlineData("en", "High", "Approved", "User story", "Covered", "Linked", "Unlinked", "Stale only", "Yes")]
    [InlineData("vi", "Cao", "Đã duyệt", "Câu chuyện người dùng", "Đã có kiểm thử", "Đã liên kết", "Chưa liên kết", "Chỉ có liên kết lỗi thời", "Có")]
    public void Map_ClosedValues_AreLocalized(
        string language,
        string priority,
        string state,
        string kind,
        string covered,
        string linked,
        string unlinked,
        string staleOnly,
        string staleFlag)
    {
        var cells = AllCells(ReportRenderFixtures.Document(language));

        cells.ShouldContain(priority);
        cells.ShouldContain(state);
        cells.ShouldContain(kind);
        cells.ShouldContain(covered);
        cells.ShouldContain(linked);
        cells.ShouldContain(unlinked);
        cells.ShouldContain(staleOnly);
        cells.ShouldContain(staleFlag);
        foreach (var raw in new[] { "high", "approved", "user_story", "covered", "linked", "unlinked", "stale_only" })
        {
            cells.ShouldNotContain(raw);
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("vi")]
    public void Map_UnknownClosedValues_PassThroughUnchanged(string language)
    {
        var source = ReportSectionFixture.Source(language);
        source = source with
        {
            Requirements = [source.Requirements[0] with { Kind = "future_kind" }],
            Cases = [source.Cases[0] with { Priority = "future_priority", State = "future_state" }],
        };
        var cells = AllCells(ReportDocumentMapper.Map(ReportRenderFixtures.Payload(source)));

        cells.ShouldContain("future_kind");
        cells.ShouldContain("future_priority");
        cells.ShouldContain("future_state");
    }

    [Fact]
    public void Map_UnknownTraceabilityStatus_PassesThroughUnchanged()
    {
        var payload = Edit(root => SectionData(root, ReportSectionIds.Traceability)["requirement_rows"]![0]!["status"] = "future_status");

        AllCells(ReportDocumentMapper.Map(payload)).ShouldContain("future_status");
    }

    [Fact]
    public void Map_EmptySections_ThrowsMalformedPayload()
    {
        var payload = Edit(root => root["sections"] = new JsonArray());

        var error = Should.Throw<ReportRenderException>(() => ReportDocumentMapper.Map(payload));

        error.Code.ShouldBe("malformed_payload");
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
    [InlineData("en", "Checklist items", "Covered")]
    [InlineData("vi", "Mục checklist", "Đã có kiểm thử")]
    public void Map_ItemOnlyRequirementLink_KeepsPinnedTargetTitle(string language, string itemHeader, string covered)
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
        var row = table.Rows.Single(row => row[0] == "REQ-1 Authenticate");

        row[1].ShouldBe("2");
        row[2].ShouldBe(covered);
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

    private static List<string> AllCells(ReportDocument document) =>
        document.Sections.SelectMany(section => section.Blocks).OfType<ReportTable>()
            .SelectMany(table => table.Rows).SelectMany(row => row).ToList();

    private static JsonObject SectionData(JsonObject root, string id) =>
        root["sections"]!.AsArray()
            .Select(node => node!.AsObject())
            .First(section => section["id"]!.GetValue<string>() == id)["data"]!
            .AsObject();

    [Fact]
    public void Map_OpenBugsMember_RendersTheTableAfterTheStaleRequirements()
    {
        var document = ReportRenderFixtures.Document("en");
        var cases = document.Sections.Single(section => section.Id == ReportSectionIds.TestCases);
        cases.Blocks.OfType<ReportHeading>().Select(heading => heading.Text).ShouldNotContain("Open bugs");

        var payload = JsonNode.Parse(ReportRenderFixtures.Payload("en").GetRawText())!;
        var data = payload["sections"]!.AsArray().Single(section => section!["id"]!.GetValue<string>() == ReportSectionIds.TestCases)!["data"]!;
        data["labels"]!["open_bugs"] = "Open bugs";
        data["groups"]![0]!["cases"]![0]!["open_bugs"] = new JsonArray
        {
            new JsonObject { ["key"] = "ENG-2", ["title"] = "Crash", ["url"] = "https://linear.app/acme/issue/ENG-2" },
            new JsonObject { ["key"] = "BUG-1", ["title"] = "BUG-1", ["url"] = null },
        };
        using var reconstructed = JsonDocument.Parse(payload.ToJsonString());

        var mapped = ReportDocumentMapper.Map(reconstructed.RootElement.Clone());
        var mappedCases = mapped.Sections.Single(section => section.Id == ReportSectionIds.TestCases);
        var headingIndex = mappedCases.Blocks.ToList().FindIndex(block => block is ReportHeading heading && heading.Text == "Open bugs");
        headingIndex.ShouldBeGreaterThanOrEqualTo(0);
        var table = mappedCases.Blocks[headingIndex + 1].ShouldBeOfType<ReportTable>();
        table.Columns.ShouldBe(["Reference", "Title", "URL"]);
        table.Rows.Count.ShouldBe(2);
        table.Rows[0].ShouldBe(["ENG-2", "Crash", "https://linear.app/acme/issue/ENG-2"]);
        table.Rows[1].ShouldBe(["BUG-1", "BUG-1", ""]);
    }

    [Theory]
    [InlineData("en", "Open bugs", "Reference", "Title", "URL")]
    [InlineData("vi", "Lỗi đang mở", "Tham chiếu", "Tiêu đề", "Đường dẫn")]
    public void Map_OpenBugsMember_LabelsFollowTheSnapshotLanguage(
        string language, string heading, string reference, string title, string url)
    {
        var payload = JsonNode.Parse(ReportRenderFixtures.Payload(language).GetRawText())!;
        var data = payload["sections"]!.AsArray().Single(section => section!["id"]!.GetValue<string>() == ReportSectionIds.TestCases)!["data"]!;
        data["labels"]!["open_bugs"] = heading;
        data["groups"]![0]!["cases"]![0]!["open_bugs"] = new JsonArray
        {
            new JsonObject { ["key"] = "ENG-2", ["title"] = "Crash", ["url"] = "https://linear.app/acme/issue/ENG-2" },
        };
        using var reconstructed = JsonDocument.Parse(payload.ToJsonString());

        var mapped = ReportDocumentMapper.Map(reconstructed.RootElement.Clone());
        var blocks = mapped.Sections.Single(section => section.Id == ReportSectionIds.TestCases).Blocks;
        blocks.OfType<ReportHeading>().Select(block => block.Text).ShouldContain(heading);
        blocks.OfType<ReportTable>().Single(table => table.Columns.Count == 3 && table.Columns[0] == reference)
            .Columns.ShouldBe(new[] { reference, title, url });
    }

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
