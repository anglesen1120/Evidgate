using System.Net;
using Evidgate.Modules.Authoring.Trackers.Application;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FakeImportSource;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The run's bounds and side records: the default deadline and parent-link bound, flushing links held back by the
/// bound, a throttle wait that cannot fit before the deadline, a contended page that keeps the committed pages, the
/// Jira connection bound to its first site, and the audit and response counts.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerImportLimitsTests
{
    private readonly PostgresTenancyFixture _fixture;

    public TrackerImportLimitsTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public void Limits_Defaults_KeepTheRunUnderTheProxyTimeoutAndBoundParentLinks()
    {
        var limits = new TrackerImportLimits();

        limits.Deadline.ShouldBe(TimeSpan.FromSeconds(45));
        limits.MaxLinksPerUnit.ShouldBe(200);
    }

    [Fact]
    public async Task Import_LateParentWithManyChildren_FlushesLinksInBoundedUnits()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture, new TrackerImportLimits { MaxLinksPerUnit = 2 });
        world.Source.Pages[Start] = PageOf("c2", [.. Enumerable.Range(0, 5).Select(index => Issue($"S{index}", TrackerItemKind.Story, "E1"))]);
        world.Source.Pages["c2"] = PageOf(null, Issue("E1", TrackerItemKind.Epic));

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Flag("partial").ShouldBeFalse();
        answer.Count("parents_unresolved").ShouldBe(0);
        answer.Count("requirements_updated").ShouldBe(5);
        (await world.CountAsync("requirement", $"kind = 'user_story' and parent_requirement_id = {world.RequirementOf("KEY-E1")}")).ShouldBe(5);
        (await world.CountAsync("requirement_version")).ShouldBe(6);
        var updates = await world.World.Fixture.ColumnAsync<int>(
            world.World.Database,
            $"""
            select (metadata->>'requirements_updated')::int
              from public.audit_log
             where org_id = '{world.World.Org:D}' and action = 'tracker.import.page'
             order by seq
            """);
        updates.Max().ShouldBeLessThanOrEqualTo(2);
        updates.Sum().ShouldBe(5);
    }

    [Fact]
    public async Task Import_ThrottleWaitThatWouldOutlastTheDeadline_StopsThrottledAtOnce()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture, new TrackerImportLimits { Deadline = TimeSpan.FromSeconds(30) });
        world.Source.Pages[Start] = PageOf("c2", Issue("A", TrackerItemKind.Bug));
        world.Source.Pages["c2"] = new ImportPageResult.Throttled(TimeSpan.FromMinutes(10));

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Flag("partial").ShouldBeTrue();
        answer.Optional("stop_reason").ShouldBe("throttled");
        answer.Optional("next_cursor").ShouldBe("c2");
        answer.Count("issues_read").ShouldBe(1);
        world.Source.Calls.Count.ShouldBe(2);
        world.Waits.ShouldBeEmpty();
    }

    [Fact]
    public async Task Import_SecondPageBlockedByAnotherWriter_ReturnsPartialUnavailableAtTheSameCursor()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("P1", TrackerItemKind.Bug));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        await using var connection = await world.World.Fixture.OpenSuperuserAsync(world.World.Database);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var lockRow = new NpgsqlCommand(
            $"select id from public.tracker_item where org_id = '{world.World.Org:D}' and provider_id = 'P1' for update", connection, transaction))
        {
            await lockRow.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        }

        world.Source.Pages[Start] = PageOf("c2", Issue("P0", TrackerItemKind.Bug));
        world.Source.Pages["c2"] = PageOf(null, Issue("P1", TrackerItemKind.Bug));
        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Flag("partial").ShouldBeTrue();
        answer.Optional("stop_reason").ShouldBe("unavailable");
        answer.Optional("next_cursor").ShouldBe("c2");
        answer.Count("issues_read").ShouldBe(1);
        (await world.CountAsync("tracker_item", "provider_id = 'P0'")).ShouldBe(1);
    }

    [Fact]
    public async Task Import_JiraConnection_IsBoundToTheFirstSiteAndRefusesAnother()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture, provider: TrackerProvider.JiraCloud);
        world.Source.Pages[Start] = PageOf(null, Issue("B1", TrackerItemKind.Bug));

        var first = await world.ImportAsync(new { resource_id = "site-one" });
        first.Status.ShouldBe(HttpStatusCode.OK);
        (await UpstreamResourceAsync(world)).ShouldBe("site-one");

        var refused = await world.ImportAsync(new { resource_id = "site-two" });

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("request_invalid");
        refused.Body.GetRawText().ShouldContain("/resource_id");
        (await UpstreamResourceAsync(world)).ShouldBe("site-one");
        (await world.CountAsync("tracker_item")).ShouldBe(1);

        var again = await world.ImportAsync(new { resource_id = "site-one" });
        again.Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Import_LinearConnection_IsNotBoundToOneTeam()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("B1", TrackerItemKind.Bug));

        var first = await world.ImportAsync(new { resource_id = "team-1" });
        var second = await world.ImportAsync(new { resource_id = "team-2" });

        first.Status.ShouldBe(HttpStatusCode.OK);
        second.Status.ShouldBe(HttpStatusCode.OK);
        (await UpstreamResourceAsync(world)).ShouldBeNull();
    }

    [Fact]
    public async Task Import_AuditRow_RecordsProviderAndResource()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("B1", TrackerItemKind.Bug));

        (await world.ImportAsync(new { resource_id = "team-9" })).Status.ShouldBe(HttpStatusCode.OK);

        var metadata = await world.World.Fixture.ScalarAsync<string>(
            world.World.Database,
            $"""
            select (metadata->>'provider') || '|' || (metadata->>'resource_id')
              from public.audit_log
             where org_id = '{world.World.Org:D}' and action = 'tracker.import.page'
             order by seq desc
             limit 1
            """);
        metadata.ShouldBe("linear|team-9");
    }

    [Fact]
    public async Task Import_PageWithIssuesSkippedByTheSource_CountsThemInIssuesReadAndSkipped()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = new ImportPageResult.Page([Issue("S1")], null, Skipped: 2);

        var answer = await world.ImportAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Count("issues_read").ShouldBe(3);
        answer.Count("skipped").ShouldBe(2);
        answer.Count("requirements_created").ShouldBe(1);
    }

    private static async Task<string?> UpstreamResourceAsync(TrackerImportWorld world) =>
        await world.World.Fixture.ScalarAsync<string>(
            world.World.Database,
            $"select upstream_resource_id from public.tracker_connection where org_id = '{world.World.Org:D}' and id = '{world.Connection:D}'");
}
