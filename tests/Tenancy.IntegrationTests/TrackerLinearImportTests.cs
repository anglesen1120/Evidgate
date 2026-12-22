using System.Text.Json;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.LinearTestSupport;

namespace Tenancy.IntegrationTests;

public sealed class TrackerLinearImportTests
{
    [Fact]
    public async Task FetchPage_MixedIssues_SeparatesStoriesEpicsBugsAndOthers()
    {
        var host = Host(Fixture("issues-mixed.json"));

        var page = (await Source(host).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).AsPage();

        page.NextCursor.ShouldBeNull();
        page.Issues.Select(issue => (issue.Key, issue.Kind)).ShouldBe(
        [
            ("PLAT-1", TrackerItemKind.Story),
            ("PLAT-2", TrackerItemKind.Epic),
            ("PLAT-3", TrackerItemKind.Bug),
            ("PLAT-4", TrackerItemKind.Other),
            ("PLAT-5", TrackerItemKind.Other),
        ]);
        page.Issues.Where(issue => issue.Kind != TrackerItemKind.Story).ShouldAllBe(issue => issue.AcceptanceCriteria.Count == 0);
    }

    [Fact]
    public async Task FetchPage_Story_KeepsProviderIdParentAndBothCriteriaSources()
    {
        var host = Host(Fixture("issues-mixed.json"));

        var page = (await Source(host).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).AsPage();

        // The story lists its epic by provider id although the epic only arrives later on the page.
        var story = page.Issues[0];
        story.ProviderId.ShouldBe("iss-story");
        story.ParentProviderId.ShouldBe("iss-epic");
        page.Issues[1].ProviderId.ShouldBe("iss-epic");
        story.Title.ShouldBe("Sign in with a work email");
        story.Body.ShouldBe("As a tester I sign in.\n\n## Notes\nSee the design.");
        story.Url.ShouldBe("https://linear.app/evidgate/issue/PLAT-1/sign-in");
        story.AcceptanceCriteria.ShouldBe(
        [
            "Login works with a valid email",
            "Logout ends the session and clears the cookie",
            "Locked accounts are refused",
            "Rate limit applies\nAfter five failed tries.",
        ]);
    }

    [Fact]
    public async Task FetchPage_LabelledSubIssue_IsItsOwnOtherItemWithItsParent()
    {
        var host = Host(Fixture("issues-mixed.json"));

        var page = (await Source(host).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).AsPage();

        var ac = page.Issues.Single(issue => issue.ProviderId == "iss-ac");
        ac.Kind.ShouldBe(TrackerItemKind.Other);
        ac.ParentProviderId.ShouldBe("iss-story");
    }

    [Fact]
    public async Task FetchPage_HostileDescriptionAndForeignUrl_AreDroppedNotFetched()
    {
        var host = Host(Fixture("issues-mixed.json"));

        var page = (await Source(host).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).AsPage();

        var chore = page.Issues.Single(issue => issue.Key == "PLAT-4");
        chore.Body.ShouldContain("Cleanup diagram done.");
        chore.Body.ShouldNotContain("<");
        chore.Body.ShouldNotContain("evil.test");
        chore.Url.ShouldBeNull();
        page.Issues[0].Url.ShouldNotBeNull();
        host.Requests.ShouldAllBe(request => request.Uri == new Uri("https://api.linear.app/graphql"));
    }

    [Theory]
    [InlineData("Defect", "Bug")]
    [InlineData("defect", "Bug")]
    [InlineData(null, "Other")]
    public async Task FetchPage_BugLabel_ComesFromTheFilterElseBug(string? bugLabel, string expected)
    {
        var host = Host(Fixture("issues-page-more.json"));

        var page = (await Source(host).FetchPageAsync(Token, Filter(bugLabel: bugLabel), null, TestContext.Current.CancellationToken)).AsPage();

        page.Issues.Single().Kind.ToString().ShouldBe(expected);
    }

    [Fact]
    public async Task FetchPage_MoreResults_ReturnsCursorAndSendsItAsVariable()
    {
        var host = Host(request => Json(request.Variables.GetProperty("after").ValueKind == JsonValueKind.String
            ? Fixture("issues-mixed.json")
            : Fixture("issues-page-more.json")));
        var source = Source(host);

        var first = (await source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).AsPage();
        var second = (await source.FetchPageAsync(Token, Filter(), first.NextCursor, TestContext.Current.CancellationToken)).AsPage();

        first.NextCursor.ShouldBe("cursor-page-2");
        second.NextCursor.ShouldBeNull();
        host.IssueRequests.Select(request => request.Variables.GetProperty("after").GetString())
            .ShouldBe([null, "cursor-page-2"]);
    }

    [Fact]
    public async Task FetchPage_LaterPages_ReadTheTeamListOnceAndRevalidateANewTokenOrTeam()
    {
        var host = Host(Fixture("issues-mixed.json"));
        var source = Source(host);

        (await source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).AsPage();
        (await source.FetchPageAsync(Token, Filter(), "cursor-page-2", TestContext.Current.CancellationToken)).AsPage();
        host.Requests.Count(request => request.Query == LinearQueries.Teams).ShouldBe(1);

        (await source.FetchPageAsync("another-token-canary", Filter(), null, TestContext.Current.CancellationToken)).AsPage();
        host.Requests.Count(request => request.Query == LinearQueries.Teams).ShouldBe(2);

        (await source.FetchPageAsync("another-token-canary", Filter(team: "team-other"), null, TestContext.Current.CancellationToken))
            .ShouldBe(new ImportPageResult.Failed("resource_not_offered"));
        host.Requests.Count(request => request.Query == LinearQueries.Teams).ShouldBe(3);
    }

    [Fact]
    public async Task FetchPage_RepeatedCursor_IsRefusedInsteadOfLooping()
    {
        var host = Host(Fixture("issues-page-more.json"));

        var repeated = await Source(host).FetchPageAsync(Token, Filter(), "cursor-page-2", TestContext.Current.CancellationToken);
        var fresh = await Source(host).FetchPageAsync(Token, Filter(), "cursor-page-1", TestContext.Current.CancellationToken);

        repeated.ShouldBe(new ImportPageResult.Failed("invalid_response"));
        fresh.AsPage().NextCursor.ShouldBe("cursor-page-2");
    }

    [Fact]
    public async Task FetchPage_TeamProjectCycle_TravelAsVariablesAgainstConstantQueryText()
    {
        var host = Host(Fixture("issues-mixed.json"));
        const string hostile = "p-1\") { id } } mutation { issueDelete(id: \"1\") { success } } #";

        await Source(host).FetchPageAsync(Token, Filter(project: hostile, cycle: "c-1"), null, TestContext.Current.CancellationToken);
        await Source(host).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);

        var scoped = host.IssueRequests.First();
        scoped.Query.ShouldBe(LinearQueries.Issues);
        scoped.Query.ShouldNotContain("mutation");
        scoped.Query.ShouldNotContain("team-1");
        scoped.Query.ShouldNotContain("c-1");
        var filter = scoped.Variables.GetProperty("filter");
        filter.GetProperty("team").GetProperty("id").GetProperty("eq").GetString().ShouldBe("team-1");
        filter.GetProperty("project").GetProperty("id").GetProperty("eq").GetString().ShouldBe(hostile);
        filter.GetProperty("cycle").GetProperty("id").GetProperty("eq").GetString().ShouldBe("c-1");

        var plain = host.IssueRequests.Last();
        plain.Query.ShouldBe(LinearQueries.Issues);
        plain.Variables.GetProperty("filter").TryGetProperty("project", out _).ShouldBeFalse();
        plain.Variables.GetProperty("filter").TryGetProperty("cycle", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task FetchPage_EveryRequest_IsAReadOnlyBearerPostToTheFixedEndpoint()
    {
        var host = Host(Fixture("issues-mixed.json"));
        var source = Source(host);

        await source.ListResourcesAsync(Token, TestContext.Current.CancellationToken);
        await source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);

        host.Requests.Count.ShouldBe(3);
        host.IssueRequests.Count().ShouldBe(1);
        foreach (var request in host.Requests)
        {
            request.Method.ShouldBe(HttpMethod.Post);
            request.Uri.ShouldBe(new Uri("https://api.linear.app/graphql"));
            request.Authorization.ShouldBe($"Bearer {Token}");
            request.Query.ShouldStartWith("query ");
            request.Query.ShouldNotContain("mutation");
            request.Body.ShouldNotContain(Token);
        }
    }

    [Fact]
    public async Task FetchPage_LongMultibyteText_IsCutInCodePointsNotUtf16Units()
    {
        const string astral = "\U0001D4B3";
        var criteria = string.Join('\n', Enumerable.Range(0, 60).Select(n => $"- {n} {string.Concat(Enumerable.Repeat(astral, 2_100))}"));
        var node = new
        {
            id = "iss-long",
            identifier = "PLAT-7",
            title = string.Concat(Enumerable.Repeat(astral, 250)),
            description = string.Concat(Enumerable.Repeat(astral, 25_000)) + "\n## Acceptance criteria\n" + criteria,
            url = (string?)null,
            parent = (object?)null,
            labels = new { nodes = new[] { new { name = "story" } } },
            children = new { nodes = Array.Empty<object>() },
        };
        var json = JsonSerializer.Serialize(new { data = new { issues = new { nodes = new[] { node }, pageInfo = new { hasNextPage = false, endCursor = (string?)null } } } });

        var page = (await Source(Host(json)).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).AsPage();

        var issue = page.Issues.Single();
        issue.Title.EnumerateRunes().Count().ShouldBe(200);
        issue.Body.EnumerateRunes().Count().ShouldBe(20_000);
        issue.Body.Length.ShouldBe(40_000);
        issue.AcceptanceCriteria.Count.ShouldBe(50);
        issue.AcceptanceCriteria.ShouldAllBe(text => text.EnumerateRunes().Count() <= 2_000);
        issue.AcceptanceCriteria[0].EnumerateRunes().Count().ShouldBe(2_000);
    }

    [Fact]
    public async Task FetchPage_ChildCriteriaQuery_FiltersBothLabelsCaseInsensitively()
    {
        var host = Host(Fixture("issues-mixed.json"));

        (await Source(host).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).AsPage();

        var query = host.Requests.Single(request => request.Query.Contains("query Issues", StringComparison.Ordinal)).Query;
        query.ShouldContain(
            "children(first: 50, filter: { labels: { or: [{ name: { eqIgnoreCase: \"acceptance criteria\" } }, { name: { eqIgnoreCase: \"ac\" } }] } })");
    }

    [Fact]
    public async Task FetchPage_PathologicalHeading_DoesNotFailThePage()
    {
        var description = "# a" + new string(' ', 1_000) + "b";
        var bad = new { id = "long", identifier = "PLAT-1", title = "long heading", description, labels = new { nodes = new[] { new { name = "story" } } } };
        var good = new { id = "good", identifier = "PLAT-2", title = "valid", description = "ordinary", labels = new { nodes = new[] { new { name = "story" } } } };
        var body = JsonSerializer.Serialize(new { data = new { issues = new { nodes = new[] { bad, good }, pageInfo = new { hasNextPage = false } } } });

        var page = (await Source(Host(body)).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).AsPage();

        page.Issues.Select(issue => issue.ProviderId).ShouldBe(["long", "good"]);
        page.Issues[0].Body.ShouldBe(description);
        page.Issues[1].Body.ShouldBe("ordinary");
    }
}
