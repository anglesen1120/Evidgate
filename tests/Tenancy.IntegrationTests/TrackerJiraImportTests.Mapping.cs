using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class TrackerJiraImportTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FetchPage_StructuredIssuesInEitherOrder_MapKindsAndStableParentId(bool reverse)
    {
        var root = JsonNode.Parse(Fixture("structured.json"))!.AsObject();
        if (reverse)
        {
            var issues = root["issues"]!.AsArray().Select(item => item!.DeepClone()).Reverse().ToArray();
            root["issues"] = new JsonArray(issues);
        }

        using var rig = Rig.Serving(root.ToJsonString());
        var page = (await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();

        var story = page.Issues.Single(issue => issue.ProviderId == "101");
        story.Kind.ShouldBe(TrackerItemKind.Story);
        story.Key.ShouldBe("DEMO-1");
        story.ParentProviderId.ShouldBe("102");
        story.Title.ShouldBe("A story");
        story.Body.ShouldBe("Intro plain\n\nNotes\n\nKeep these notes");
        story.Url.ShouldBe("https://demo.atlassian.net/browse/DEMO-1");
        string.Join('|', story.AcceptanceCriteria).ShouldBe("First criterion|Second criterion");
        var epic = page.Issues.Single(issue => issue.ProviderId == "102");
        epic.Kind.ShouldBe(TrackerItemKind.Epic);
        epic.ParentProviderId.ShouldBeNull();
        page.Issues.Single(issue => issue.ProviderId == "103").Kind.ShouldBe(TrackerItemKind.Bug);
        page.Issues.Single(issue => issue.ProviderId == "104").Kind.ShouldBe(TrackerItemKind.Other);
        page.Issues.Where(issue => issue.Kind != TrackerItemKind.Story).ShouldAllBe(issue => issue.AcceptanceCriteria.Count == 0);
        page.Issues.ShouldAllBe(issue => !issue.Body.Contains("foreign.example", StringComparison.Ordinal));
        rig.Handler.Uris.Count.ShouldBe(2);
    }

    [Fact]
    public async Task FetchPage_CustomFieldAsAdfOrString_PrefersItAndFallsBackWhenEmpty()
    {
        using var rig = Rig.Serving(Fixture("custom-field.json"));
        var page = (await rig.Source.FetchPageAsync(Token, Filter(acceptanceField: "customfield_10042"), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();

        string.Join('|', page.Issues[0].AcceptanceCriteria).ShouldBe("Field one|Field two");
        page.Issues[0].Body.ShouldBe("Body text");
        string.Join('|', page.Issues[1].AcceptanceCriteria).ShouldBe("Plain one|Plain two");
        string.Join('|', page.Issues[2].AcceptanceCriteria).ShouldBe("Fallback one");
        page.Issues[2].Body.ShouldBe("Body\n\nNotes\n\nAfter");
        rig.Handler.Uris.Count.ShouldBe(2);
    }

    [Theory]
    [InlineData("{\"type\":\"doc\",\"version\":1,\"content\":[{\"type\":\"paragraph\",\"content\":[]}]}")]
    [InlineData("{\"type\":\"doc\",\"version\":1,\"content\":[{\"type\":\"paragraph\",\"content\":[{\"type\":\"text\",\"text\":\"   \"}]}]}")]
    [InlineData("\"   \\n\\t \"")]
    public async Task FetchPage_BlankCustomField_FallsBackToDescriptionCriteria(string customField)
    {
        var body = $$$"""
            {"isLast":true,"issues":[{
              "id":"301","key":"DEMO-31","fields":{
                "summary":"Blank field falls back","issuetype":{"name":"Story"},
                "description":{"type":"doc","version":1,"content":[
                  {"type":"paragraph","content":[{"type":"text","text":"Body"}]},
                  {"type":"heading","attrs":{"level":3},"content":[{"type":"text","text":"Acceptance criteria"}]},
                  {"type":"bulletList","content":[{"type":"listItem","content":[
                    {"type":"paragraph","content":[{"type":"text","text":"From description"}]}]}]}
                ]},
                "customfield_10042":{{{customField}}}
              }}]}
            """;
        using var rig = Rig.Serving(body);

        var page = (await rig.Source.FetchPageAsync(Token, Filter(acceptanceField: "customfield_10042"), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();

        page.Issues.ShouldHaveSingleItem().AcceptanceCriteria.ShouldBe(["From description"]);
        page.Issues[0].Body.ShouldBe("Body");
    }

    [Fact]
    public async Task FetchPage_PageOverTwoMiB_IsReadWithinTheEightMiBPageCap()
    {
        var body = JsonSerializer.Serialize(new
        {
            isLast = true,
            issues = new[]
            {
                new
                {
                    id = "1", key = "DEMO-1",
                    fields = new
                    {
                        summary = "Large page", issuetype = new { name = "Story" },
                        description = new
                        {
                            type = "doc", version = 1,
                            content = new[]
                            {
                                new
                                {
                                    type = "paragraph",
                                    content = new[] { new { type = "text", text = new string('a', 2_500_000) } },
                                },
                            },
                        },
                    },
                },
            },
        });
        using var rig = Rig.Serving(body);

        var page = (await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();

        page.Issues.ShouldHaveSingleItem().Body.EnumerateRunes().Count().ShouldBe(20_000);
    }

    [Fact]
    public async Task FetchPage_AdfBoldOrMarkdownHeading_ExtractsOnlyTheCriteriaSection()
    {
        using var rig = Rig.Serving(Fixture("heading-fallback.json"));
        var page = (await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();

        string.Join('|', page.Issues[0].AcceptanceCriteria).ShouldBe("Criterion as paragraph|Second paragraph");
        page.Issues[0].Body.ShouldBe("Before\n\nOut of scope\n\nAfter");
        string.Join('|', page.Issues[1].AcceptanceCriteria).ShouldBe("Alpha|Beta");
        page.Issues[1].Body.ShouldBe("Intro line\n\nNotes\n\nTail");
        page.Issues[2].AcceptanceCriteria.ShouldBeEmpty();
        page.Issues[2].Body.ShouldBe("Only a body");
    }

    [Fact]
    public async Task FetchPage_MultibyteTextAndManyCriteria_CapsByCodePointWithoutSplittingPairs()
    {
        var emoji = char.ConvertFromUtf32(0x1F680);
        var description = string.Concat(Enumerable.Repeat(emoji, 25_000));
        var title = string.Concat(Enumerable.Repeat(emoji, 250));
        // A multibyte but non-astral criterion keeps 60 of them under the page byte cap once JSON escapes them.
        var criterion = new string('\u20ac', 3000);
        var body = JsonSerializer.Serialize(new
        {
            isLast = true,
            issues = new[]
            {
                new
                {
                    id = "1", key = "DEMO-1",
                    fields = new
                    {
                        summary = title, issuetype = new { name = "Story" }, description,
                        customfield_10042 = string.Join('\n', Enumerable.Repeat("- " + criterion, 60)),
                    },
                },
            },
        });
        using var rig = Rig.Serving(body);
        var page = (await rig.Source.FetchPageAsync(Token, Filter(acceptanceField: "customfield_10042"), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();

        var issue = page.Issues.ShouldHaveSingleItem();
        issue.Body.EnumerateRunes().Count().ShouldBe(20_000);
        issue.Title.EnumerateRunes().Count().ShouldBe(200);
        issue.AcceptanceCriteria.Count.ShouldBe(50);
        issue.AcceptanceCriteria.ShouldAllBe(entry => entry.EnumerateRunes().Count() == 2000);
        issue.Body.ShouldBe(string.Concat(Enumerable.Repeat(emoji, 20_000)));
    }

    [Fact]
    public async Task FetchPage_NonProviderDisplayUrl_IsNeverReturnedOrRequested()
    {
        using var rig = new Rig(request => request.RequestUri?.AbsolutePath == ResourcesPath
            ? Json(Fixture("accessible-resources.json"))
            : Json("{\"isLast\":true,\"issues\":[{\"id\":\"1\",\"key\":\"DEMO-1\",\"fields\":{\"summary\":\"Safe\",\"issuetype\":{\"name\":\"Story\"}}}]}"));

        var page = (await rig.Source.FetchPageAsync(Token, Filter("22222222-3333-4444-5555-666666666666"), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();

        page.Issues.ShouldHaveSingleItem().Url.ShouldBeNull();
        rig.Handler.Uris.ShouldAllBe(uri => uri.Host == "api.atlassian.com");
    }

    [Fact]
    public async Task FetchPage_LoneSurrogateSummary_SkipsOnlyThatIssue()
    {
        const string body = """
            {"issues":[
              {"id":"1","key":"DEMO-1","fields":{"summary":"\uD800"}},
              {"id":"2","key":"DEMO-2","fields":{"summary":"valid"}}
            ],"isLast":true}
            """;
        using var rig = Rig.Serving(body);

        var page = (await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();

        page.Issues.Select(issue => issue.ProviderId).ShouldBe(["2"]);
        page.Issues.Single().Title.ShouldBe("valid");
        page.Skipped.ShouldBe(1);
    }

    [Fact]
    public async Task FetchPage_LoneSurrogateCursor_IsInvalidResponse()
    {
        using var rig = Rig.Serving("""{"issues":[],"isLast":false,"nextPageToken":"\uD800"}""");

        (await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken))
            .ShouldBe(new ImportPageResult.Failed("invalid_response"));
    }
}
