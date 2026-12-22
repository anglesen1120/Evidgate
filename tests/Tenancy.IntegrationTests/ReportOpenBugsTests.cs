using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application.Reports;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using static Tenancy.IntegrationTests.ReportTestWorld;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Open tracker bugs in a published report snapshot: a report built before a link keeps its bytes, a later report
/// shows direct and via-automated bugs once, and closing or unlinking a bug changes only reports built afterwards.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ReportOpenBugsTests(PostgresTenancyFixture fixture)
{
    private static readonly string[] CasesSection = ["test_cases"];
    private const string Hash = "sha256:0000000000000000000000000000000000000000000000000000000000000000";

    [Fact]
    public async Task LinkAfterPublish_KeepsTheEarlyReportBytes_AndTheNextReportShowsTheBug()
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var tree = await SeedTreeAsync(world);
        var bugs = await SeedBugsAsync(world);

        var early = await PublishAsync(world, tree.Node);
        early.Payload.ShouldNotContain("open_bugs");
        var earlyRendered = await DownloadAsync(world, early.Id);

        await LinkDirectAsync(world, bugs.OpenLinear, tree.ManualCase);
        await LinkAutomatedAsync(world, bugs.OpenLinear, tree.AutomatedCase);
        await LinkAutomatedAsync(world, bugs.OpenJira, tree.AutomatedCase);
        await LinkDirectAsync(world, bugs.ClosedJira, tree.ManualCase);
        await LinkDirectAsync(world, bugs.Story, tree.ManualCase);
        // A later sync may reclassify a linked bug; the link stays and the report no longer shows it.
        await fixture.ExecuteAsync(world.Database, $"update public.tracker_item set kind = 'story' where id = '{bugs.Story:D}'");

        var earlyAfterLinks = await StoredAsync(world, early.Id);
        earlyAfterLinks.Payload.ShouldBe(early.Payload);
        earlyAfterLinks.Hash.ShouldBe(early.Hash);
        (await DownloadAsync(world, early.Id)).ShouldBe(earlyRendered);

        var linked = await PublishAsync(world, tree.Node);
        linked.Payload.ShouldNotBe(early.Payload);
        (await DownloadAsync(world, linked.Id)).ShouldNotBe(earlyRendered);
        var data = SectionData(linked.Payload, "test_cases");
        data.GetProperty("labels").GetProperty("open_bugs").GetString().ShouldBe("Open bugs");
        var open = CaseOf(data, "LINK-001").GetProperty("open_bugs");
        var rows = open.EnumerateArray().ToList();
        rows.Select(row => row.GetProperty("key").GetString()).ShouldBe(["BUG-1", "ENG-2"]);
        rows[0].GetProperty("title").GetString().ShouldBe("BUG-1");
        rows[0].GetProperty("url").GetString().ShouldBe("https://acme.atlassian.net/browse/BUG-1");
        rows[1].GetProperty("title").GetString().ShouldBe("Checkout crash");
        rows[1].GetProperty("url").GetString().ShouldBe("https://linear.app/acme/issue/ENG-2");
        open.GetArrayLength().ShouldBe(2);

        await fixture.ExecuteAsync(world.Database, $"""
            update public.tracker_item set is_open = false where id = '{bugs.OpenLinear:D}';
            delete from public.tracker_item_link where tracker_item_id = '{bugs.OpenJira:D}';
            """);

        var linkedAfterClose = await StoredAsync(world, linked.Id);
        linkedAfterClose.Payload.ShouldBe(linked.Payload);
        linkedAfterClose.Hash.ShouldBe(linked.Hash);

        var closed = await PublishAsync(world, tree.Node);
        closed.Payload.ShouldNotContain("open_bugs");
        closed.Payload.ShouldBe(early.Payload);
        closed.Hash.ShouldBe(early.Hash);
    }

    [Fact]
    public async Task OpenBugsPerCase_AreCappedAtTwoHundred()
    {
        await using var world = await RequirementTestWorld.StartAsync(fixture);
        var tree = await SeedTreeAsync(world);
        var connection = Guid.CreateVersion7();
        await world.Fixture.ExecuteAsync(world.Database, $"""
            insert into public.tracker_connection (id, org_id, project_id, provider, access_token_cipher)
            values ('{connection:D}', '{world.Org:D}', '{world.Project:D}', 'jira_cloud', 'probe-cipher');
            with seeded as (
                insert into public.tracker_item
                    (id, org_id, project_id, connection_id, provider_id, provider_key, kind, title, is_open, content_hash)
                select gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{connection:D}', 'b' || n, 'BUG-' || n, 'bug', 'Bug', true, '{Hash}'
                  from generate_series(1, 201) n
                returning id)
            insert into public.tracker_item_link (id, org_id, project_id, tracker_item_id, manual_test_case_id)
            select gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', id, '{tree.ManualCase:D}' from seeded;
            """);

        var report = await PublishAsync(world, tree.Node);

        CaseOf(SectionData(report.Payload, "test_cases"), "LINK-001").GetProperty("open_bugs").GetArrayLength().ShouldBe(200);
    }

    private static JsonElement SectionData(string payload, string sectionId)
    {
        using var document = JsonDocument.Parse(payload);
        return document.RootElement.GetProperty("sections").EnumerateArray()
            .Single(section => section.GetProperty("id").GetString() == sectionId)
            .GetProperty("data").Clone();
    }

    private static JsonElement CaseOf(JsonElement data, string code) =>
        data.GetProperty("groups").EnumerateArray()
            .SelectMany(group => group.GetProperty("cases").EnumerateArray())
            .Single(testCase => testCase.GetProperty("code").GetString() == code);

    private static async Task<Tree> SeedTreeAsync(RequirementTestWorld world)
    {
        var targets = await RequirementLinkTestData.SeedAsync(world);
        var node = await world.Fixture.ScalarAsync<Guid>(
            world.Database,
            $"select feature_node_id from public.checklist_item where id = '{targets.Item:D}'");
        return new Tree(node, targets.ApprovedCase, targets.AutomatedCase);
    }

    private static async Task<Bugs> SeedBugsAsync(RequirementTestWorld world)
    {
        var linear = Guid.CreateVersion7();
        var jira = Guid.CreateVersion7();
        var openLinear = Guid.CreateVersion7();
        var openJira = Guid.CreateVersion7();
        var closedJira = Guid.CreateVersion7();
        var story = Guid.CreateVersion7();
        await world.Fixture.ExecuteAsync(world.Database, $"""
            insert into public.tracker_connection (id, org_id, project_id, provider, access_token_cipher) values
                ('{linear:D}', '{world.Org:D}', '{world.Project:D}', 'linear', 'probe-cipher'),
                ('{jira:D}', '{world.Org:D}', '{world.Project:D}', 'jira_cloud', 'probe-cipher');
            insert into public.tracker_item
                (id, org_id, project_id, connection_id, provider_id, provider_key, kind, title, url, is_open, content_hash)
            values
                ('{openLinear:D}', '{world.Org:D}', '{world.Project:D}', '{linear:D}', 'lin-1', 'ENG-2', 'bug', 'Checkout crash',
                 'https://linear.app/acme/issue/ENG-2', true, '{Hash}'),
                ('{openJira:D}', '{world.Org:D}', '{world.Project:D}', '{jira:D}', 'jira-1', 'BUG-1', 'bug', null,
                 'https://acme.atlassian.net/browse/BUG-1', true, '{Hash}'),
                ('{closedJira:D}', '{world.Org:D}', '{world.Project:D}', '{jira:D}', 'jira-2', 'AAA-1', 'bug', 'Closed bug',
                 null, false, '{Hash}'),
                ('{story:D}', '{world.Org:D}', '{world.Project:D}', '{linear:D}', 'lin-2', 'ENG-3', 'bug', 'Story',
                 null, true, '{Hash}');
            """);
        return new Bugs(openLinear, openJira, closedJira, story);
    }

    private static Task LinkDirectAsync(RequirementTestWorld world, Guid item, Guid manualCase) =>
        world.Fixture.ExecuteAsync(world.Database, $"insert into public.tracker_item_link (id, org_id, project_id, tracker_item_id, manual_test_case_id) values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', '{item:D}', '{manualCase:D}')");

    private static Task LinkAutomatedAsync(RequirementTestWorld world, Guid item, Guid testCase) =>
        world.Fixture.ExecuteAsync(world.Database, $"insert into public.tracker_item_link (id, org_id, project_id, tracker_item_id, test_case_id) values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', '{item:D}', '{testCase:D}')");

    private static async Task<Stored> PublishAsync(RequirementTestWorld world, Guid node)
    {
        var accepted = await world.Client.SendAsync(HttpMethod.Post, ReportPath(world.Project), Caller(world), new
        {
            scope_kind = "feature_nodes",
            selected_ids = new[] { node },
            sections = CasesSection,
            language = "en",
        }, NewKey());
        accepted.Status.ShouldBe(HttpStatusCode.Accepted, accepted.ErrorMessage);
        var job = accepted.Id("job_id");
        var payload = await QueuedPayloadAsync(world, job);
        var token = TestContext.Current.CancellationToken;
        await using var services = world.Api.Services.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(payload.OrgId, payload.ProjectId, false, token);
        await ActivatorUtilities.CreateInstance<TestReportBuildJob>(services.ServiceProvider).RunAsync(payload, token);
        await scope.CommitAsync(token);

        var report = await world.Fixture.ScalarAsync<Guid>(world.Database, $"select id from public.test_report where job_id = '{job:D}'");
        return await StoredAsync(world, report);
    }

    private static async Task<byte[]> DownloadAsync(RequirementTestWorld world, Guid report)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReportPath(world.Project, $"/{report:D}/download?format=xlsx"));
        Caller(world)(request.Headers);
        request.Headers.Add("X-Request-Id", "11111111-1111-4111-8111-111111111111");
        using var response = await world.Client.SendAsync(request, TestContext.Current.CancellationToken);
        response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<Stored> StoredAsync(RequirementTestWorld world, Guid report)
    {
        var row = await world.Fixture.ScalarAsync<string>(
            world.Database,
            $"select content_hash || E'\\n' || payload::text from public.test_report where id = '{report:D}'");
        var split = row.IndexOf('\n');
        return new Stored(report, row[..split], row[(split + 1)..]);
    }

    private sealed record Tree(Guid Node, Guid ManualCase, Guid AutomatedCase);

    private sealed record Bugs(Guid OpenLinear, Guid OpenJira, Guid ClosedJira, Guid Story);

    private sealed record Stored(Guid Id, string Hash, string Payload);
}
