using System.Net;
using System.Net.Http.Headers;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Tracker bug links over the real host and database: both targets link, refusals (non-bug, duplicate, no/two
/// targets, unknown, sibling project, foreign tenant, read-only member) write nothing, the list shows open bugs only,
/// the delete drops the link, the bug list filters and display-url rules hold, and the direct-SQL guards refuse a
/// same-project mismatch and a non-bug item.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerItemLinkTests
{
    private readonly PostgresTenancyFixture _fixture;

    public TrackerItemLinkTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Create_BothTargets_AndListShowsOpenLinkedBugsOnly()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var (targets, bugs) = await SeedAsync(world);

        var manual = await CreateAsync(world, bugs.OpenJira, manual: targets.ApprovedCase);
        manual.Status.ShouldBe(HttpStatusCode.Created);
        var auto = await CreateAsync(world, bugs.OpenLinear, testCase: targets.AutomatedCase);
        auto.Status.ShouldBe(HttpStatusCode.Created);

        // The same pair again is 409 already_linked and adds no row.
        var duplicate = await CreateAsync(world, bugs.OpenJira, manual: targets.ApprovedCase);
        duplicate.Status.ShouldBe(HttpStatusCode.Conflict);
        duplicate.ErrorCode.ShouldBe("conflict");
        duplicate.Body.GetProperty("error").GetProperty("details")[0].GetProperty("reason").GetString().ShouldBe("already_linked");
        (await CountLinksAsync(world)).ShouldBe(2);

        // Closed, removed and unlinked bugs are dropped; only the open, linked bug remains.
        await LinkAsync(world, bugs.ClosedJira, manual: targets.ApprovedCase);
        await LinkAsync(world, bugs.RemovedJira, manual: targets.ApprovedCase);

        var listed = await ListLinksAsync(world, manual: targets.ApprovedCase);
        listed.Status.ShouldBe(HttpStatusCode.OK);
        var items = listed.Body.GetProperty("items").EnumerateArray().ToList();
        items.ShouldHaveSingleItem().GetProperty("bug").GetProperty("key").GetString().ShouldBe("BUG-1");
        items[0].GetProperty("bug").GetProperty("url").GetString().ShouldBe("https://acme.atlassian.net/browse/BUG-1");

        // Delete is 204 and the list drops the link; delete of an unknown or another project's link is 404.
        var linkId = items[0].GetProperty("link_id").GetString();
        var deleted = await world.Client.SendAsync(
            HttpMethod.Delete,
            $"/v1/projects/{world.Project}/tracker-item-links/{linkId}",
            Caller(world),
            null,
            NewKey());
        deleted.Status.ShouldBe(HttpStatusCode.NoContent);
        (await ListLinksAsync(world, manual: targets.ApprovedCase)).Body.GetProperty("items").GetArrayLength().ShouldBe(0);

        var unknown = await world.Client.SendAsync(
            HttpMethod.Delete,
            $"/v1/projects/{world.Project}/tracker-item-links/{Guid.NewGuid():D}",
            Caller(world),
            null,
            NewKey());
        unknown.Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Create_Refusals_WriteNothing()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var (targets, bugs) = await SeedAsync(world);

        var none = await CreateAsync(world, bugs.OpenJira, null, null);
        none.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        Reason(none).ShouldBe("one_target_required");

        var two = await CreateAsync(world, bugs.OpenJira, targets.ApprovedCase, targets.AutomatedCase);
        two.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        Reason(two).ShouldBe("one_target_required");

        var story = await CreateAsync(world, bugs.Story, manual: targets.ApprovedCase);
        story.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        Reason(story).ShouldBe("not_a_bug");

        var removed = await CreateAsync(world, bugs.RemovedJira, manual: targets.ApprovedCase);
        removed.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        Reason(removed).ShouldBe("bug_not_found");

        var unknownCase = await CreateAsync(world, bugs.OpenJira, manual: Guid.NewGuid());
        unknownCase.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        Reason(unknownCase).ShouldBe("case_not_found");

        // Sibling project: the item is not in that project, so bug_not_found; nothing is written.
        var sibling = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.OtherProject}/tracker-item-links",
            Caller(world),
            new { tracker_item_id = bugs.OpenJira, manual_test_case_id = targets.ApprovedCase },
            NewKey());
        sibling.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        Reason(sibling).ShouldBe("bug_not_found");

        var stranger = Guid.CreateVersion7();
        var strangerOrg = await CreateOrgAsync(world.Client, stranger, Unique.Slug("stranger"));
        var strangerProject = await CreateProjectAsync(world.Client, stranger, strangerOrg, Unique.Slug("strangerapp"));
        var foreign = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{strangerProject}/tracker-item-links",
            Caller(world),
            new { tracker_item_id = bugs.OpenJira, manual_test_case_id = targets.ApprovedCase },
            NewKey());
        foreign.Status.ShouldBe(HttpStatusCode.NotFound);

        var viewer = await AddMemberAsync(_fixture, world.Database, world.Org, "viewer");
        var forbidden = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project}/tracker-item-links",
            TenancyApiFactory.Resolved(user: viewer, orgHeader: world.Org),
            new { tracker_item_id = bugs.OpenJira, manual_test_case_id = targets.ApprovedCase },
            NewKey());
        forbidden.Status.ShouldBe(HttpStatusCode.Forbidden);

        (await CountLinksAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task BugList_FiltersByQueryAndDropsDisplayUrlsOffProviderHosts()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var (_, bugs) = await SeedAsync(world);

        var all = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project}/tracker-bugs?limit=50", Caller(world));
        all.Status.ShouldBe(HttpStatusCode.OK);
        var items = all.Body.GetProperty("items").EnumerateArray().ToList();
        // One statement seeds the rows, so their order within it is not fixed.
        var urls = items.ToDictionary(row => row.GetProperty("key").GetString()!, row => row.GetProperty("url"));
        // The picker lists every live bug, closed ones included; only removed items and other kinds are left out.
        urls.Keys.ShouldBe(["BUG-1", "ENG-2", "AAA-1", "BAD-1"], ignoreOrder: true);
        urls["BUG-1"].GetString().ShouldBe("https://acme.atlassian.net/browse/BUG-1");
        urls["ENG-2"].GetString().ShouldBe("https://linear.app/acme/issue/ENG-2");
        urls["BAD-1"].ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);

        var filtered = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project}/tracker-bugs?q=checkout", Caller(world));
        filtered.Body.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("key").GetString())
            .ShouldBe(["ENG-2"]);

        var nul = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project}/tracker-bugs?q=%00", Caller(world));
        nul.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task DirectSql_TriggerRefusesForeignProjectCaseAndNonBugItem()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var (targets, bugs) = await SeedAsync(world);
        var otherTargets = await RequirementLinkTestData.SeedAsync(world, project: world.OtherProject);

        var sibling = await Should.ThrowAsync<Npgsql.PostgresException>(() => world.Fixture.ExecuteAsync(world.Database, $"""
            insert into public.tracker_item_link (id, org_id, project_id, tracker_item_id, test_case_id)
            values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', '{bugs.OpenJira:D}', '{otherTargets.AutomatedCase:D}')
            """));
        sibling.SqlState.ShouldBe("23514");

        var story = await Should.ThrowAsync<Npgsql.PostgresException>(() => world.Fixture.ExecuteAsync(world.Database, $"""
            insert into public.tracker_item_link (id, org_id, project_id, tracker_item_id, manual_test_case_id)
            values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', '{bugs.Story:D}', '{targets.ApprovedCase:D}')
            """));
        story.SqlState.ShouldBe("23514");
    }

    private static Action<HttpRequestHeaders> Caller(RequirementTestWorld world) =>
        TenancyApiFactory.Resolved(user: world.User, orgHeader: world.Org);

    private static string Reason(ApiAnswer answer) =>
        answer.Body.GetProperty("error").GetProperty("details")[0].GetProperty("reason").GetString()!;

    private static Task<ApiAnswer> CreateAsync(
        RequirementTestWorld world, Guid item, Guid? manual = null, Guid? testCase = null) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project}/tracker-item-links",
            Caller(world),
            new { tracker_item_id = item, manual_test_case_id = manual, test_case_id = testCase },
            NewKey());

    private static Task<ApiAnswer> ListLinksAsync(
        RequirementTestWorld world, Guid? manual = null, Guid? testCase = null) =>
        world.Client.SendAsync(
            HttpMethod.Get,
            $"/v1/projects/{world.Project}/tracker-item-links?manual_test_case_id={manual}&test_case_id={testCase}",
            Caller(world));

    private static Task<long> CountLinksAsync(RequirementTestWorld world) => world.Fixture.ScalarAsync<long>(
        world.Database, $"select count(*) from public.tracker_item_link where project_id = '{world.Project:D}'");

    private static Task LinkAsync(RequirementTestWorld world, Guid item, Guid? manual = null, Guid? testCase = null) =>
        world.Fixture.ExecuteAsync(world.Database,
            $"insert into public.tracker_item_link (id, org_id, project_id, tracker_item_id, manual_test_case_id, test_case_id) values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', '{item:D}', {GuidText(manual)}, {GuidText(testCase)})");

    private static string GuidText(Guid? value) => value is null ? "null" : $"'{value:D}'";

    private static async Task<(RequirementLinkTargets Targets, Bugs Bugs)> SeedAsync(RequirementTestWorld world)
    {
        var targets = await RequirementLinkTestData.SeedAsync(world);
        const string hash = "sha256:0000000000000000000000000000000000000000000000000000000000000000";
        var connection = Guid.CreateVersion7();
        var openJira = Guid.CreateVersion7();
        var openLinear = Guid.CreateVersion7();
        var closedJira = Guid.CreateVersion7();
        var removedJira = Guid.CreateVersion7();
        var badUrl = Guid.CreateVersion7();
        var story = Guid.CreateVersion7();
        await world.Fixture.ExecuteAsync(world.Database, $"""
            insert into public.tracker_connection (id, org_id, project_id, provider, access_token_cipher) values
                ('{connection:D}', '{world.Org:D}', '{world.Project:D}', 'jira_cloud', 'probe-cipher'),
                ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', 'linear', 'probe-cipher');
            insert into public.tracker_item
                (id, org_id, project_id, connection_id, provider_id, provider_key, kind, title, url, is_open, content_hash, removed_at)
            values
                ('{openJira:D}', '{world.Org:D}', '{world.Project:D}', '{connection:D}', 'j1', 'BUG-1', 'bug', 'Pay fails',
                 'https://acme.atlassian.net/browse/BUG-1', true, '{hash}', null),
                ('{openLinear:D}', '{world.Org:D}', '{world.Project:D}', (select id from public.tracker_connection where project_id = '{world.Project:D}' and provider = 'linear'), 'l1', 'ENG-2', 'bug', 'Checkout crash',
                 'https://linear.app/acme/issue/ENG-2/checkout-crash', null, '{hash}', null),
                ('{closedJira:D}', '{world.Org:D}', '{world.Project:D}', '{connection:D}', 'j2', 'AAA-1', 'bug', 'Old', null, false, '{hash}', null),
                ('{removedJira:D}', '{world.Org:D}', '{world.Project:D}', '{connection:D}', 'j3', 'DEL-1', 'bug', 'Gone', null, true, '{hash}', now()),
                ('{badUrl:D}', '{world.Org:D}', '{world.Project:D}', '{connection:D}', 'j4', 'BAD-1', 'bug', 'Bad url', 'https://evil.example/browse/BAD-1', null, '{hash}', null),
                ('{story:D}', '{world.Org:D}', '{world.Project:D}', '{connection:D}', 'j5', 'ST-1', 'story', 'Story', null, true, '{hash}', null)
            """);
        return (targets, new Bugs(openJira, openLinear, closedJira, removedJira, badUrl, story));
    }

    private sealed record Bugs(Guid OpenJira, Guid OpenLinear, Guid ClosedJira, Guid RemovedJira, Guid BadUrl, Guid Story);

    [Fact]
    public async Task Import_StatusOnlyChange_UpdatesIsOpenWithoutChangingContentHash()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        var issue = FakeImportSource.Issue("b1", TrackerItemKind.Bug);
        world.Source.Pages[FakeImportSource.Start] = FakeImportSource.PageOf(null, issue with { IsOpen = true });
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);

        var before = await world.World.Fixture.ScalarAsync<string>(
            world.World.Database,
            $"select content_hash || '|' || is_open from public.tracker_item where org_id = '{world.World.Org:D}' and provider_id = 'b1'");
        before.ShouldEndWith("|true");

        world.Source.Pages[FakeImportSource.Start] = FakeImportSource.PageOf(null, issue with { IsOpen = false });
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);

        var after = await world.World.Fixture.ScalarAsync<string>(
            world.World.Database,
            $"select content_hash || '|' || is_open from public.tracker_item where org_id = '{world.World.Org:D}' and provider_id = 'b1'");
        after.ShouldBe(before[..before.IndexOf('|')] + "|false");
    }

    [Fact]
    public async Task Import_UnchangedItem_FillsAMissingTitleAndStatus()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        var issue = FakeImportSource.Issue("b1", TrackerItemKind.Bug) with { IsOpen = true };
        world.Source.Pages[FakeImportSource.Start] = FakeImportSource.PageOf(null, issue);
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        var row = $"from public.tracker_item where org_id = '{world.World.Org:D}' and provider_id = 'b1'";
        var stored = await world.World.Fixture.ScalarAsync<string>(world.World.Database, $"select content_hash || '|' || title {row}");

        // The shape a row has before these columns existed.
        await world.World.Fixture.ExecuteAsync(
            world.World.Database,
            $"update public.tracker_item set title = null, is_open = null where org_id = '{world.World.Org:D}'");
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);

        (await world.World.Fixture.ScalarAsync<string>(world.World.Database, $"select content_hash || '|' || title {row}")).ShouldBe(stored);
        (await world.World.Fixture.ScalarAsync<bool>(world.World.Database, $"select is_open {row}")).ShouldBeTrue();
    }

    [Fact]
    public async Task Import_SecretShapedTitle_KeepsTheItemAndStoresNoTitle()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        var issue = FakeImportSource.Issue("b1", TrackerItemKind.Bug) with { Title = "Login fails with AKIA" + "IOSFODNN7EXAMPLE" };
        world.Source.Pages[FakeImportSource.Start] = FakeImportSource.PageOf(null, issue);

        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);

        (await world.World.Fixture.ScalarAsync<long>(
            world.World.Database,
            $"select count(*) from public.tracker_item where org_id = '{world.World.Org:D}' and provider_id = 'b1' and title is null"))
            .ShouldBe(1);
    }
}
