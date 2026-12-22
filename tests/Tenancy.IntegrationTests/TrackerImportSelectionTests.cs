using System.Globalization;
using System.Net;
using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FakeImportSource;

namespace Tenancy.IntegrationTests;

/// <summary>
/// What a manual import leaves behind: the selection and its next daily sync time, the checkpoint reset rule, the
/// selection hash on every item it saw, and one audit entry per created or changed requirement id.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerImportSelectionTests
{
    private readonly PostgresTenancyFixture _fixture;

    public TrackerImportSelectionTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Import_SavesSelectionAndNextDailySyncTime()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("B1", TrackerItemKind.Bug));
        var before = TimeProvider.System.GetUtcNow();
        var expected = TrackerSelection.Of(Filter("team-1"));

        var answer = await world.ImportAsync();
        var after = TimeProvider.System.GetUtcNow();

        answer.Status.ShouldBe(HttpStatusCode.OK);
        var saved = await ScalarAsync<bool>(world, $$"""
            select exists(
                select 1
                  from public.tracker_sync
                 where org_id = '{{world.World.Org:D}}' and project_id = '{{world.World.Project:D}}'
                   and connection_id = '{{world.Connection:D}}'
                   and selection = '{{expected.Json.Replace("'", "''")}}'::jsonb
                   and selection_hash = '{{expected.Hash}}')
            """);
        saved.ShouldBeTrue();
        var next = TrackerSyncSchedule.NextDaily(world.Connection, before);
        var nextLater = TrackerSyncSchedule.NextDaily(world.Connection, after);
        var nextFake = TrackerSyncSchedule.NextDaily(world.Connection, world.Clock.GetUtcNow());
        var nextMatches = await ScalarAsync<bool>(world, $$"""
            select next_sync_at in ('{{next:O}}'::timestamptz, '{{nextLater:O}}'::timestamptz, '{{nextFake:O}}'::timestamptz)
              from public.tracker_sync
             where org_id = '{{world.World.Org:D}}' and connection_id = '{{world.Connection:D}}'
            """);
        nextMatches.ShouldBeTrue();
    }

    [Fact]
    public async Task Import_SameSelection_KeepsTheScanCheckpointAndVersion()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("S1"));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        await ExecuteAsync(world, $$"""
            update public.tracker_sync
               set scan_started_at = now(),
                   scan_cursor = 'c2',
                   scan_pending = '[{"child_provider_id":"S2","parent_provider_id":"E1"}]'::jsonb,
                   scan_counts = '{"read":2}'::jsonb,
                   last_counts = '{"read":9}'::jsonb
             where org_id = '{{world.World.Org:D}}' and connection_id = '{{world.Connection:D}}'
            """);
        var before = await SyncRowAsync(world);

        world.Source.Pages[Start] = PageOf(null, Issue("S1"));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);

        (await SyncRowAsync(world)).ShouldBe(before);
        var intact = await ScalarAsync<bool>(world, $$"""
            select scan_started_at is not null
               and scan_cursor = 'c2'
               and scan_pending <> '[]'::jsonb
               and scan_counts <> '{}'::jsonb
               and last_counts = '{"read":9}'::jsonb
              from public.tracker_sync
             where org_id = '{{world.World.Org:D}}' and connection_id = '{{world.Connection:D}}'
            """);
        intact.ShouldBeTrue();
    }

    [Fact]
    public async Task Import_ChangedSelection_UpdatesSelectionAndClearsTheScanCheckpoint()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("S1"));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        await ExecuteAsync(world, $$"""
            update public.tracker_sync
               set scan_started_at = now(),
                   scan_cursor = 'c2',
                   scan_pending = '[{"child_provider_id":"S2","parent_provider_id":"E1"}]'::jsonb,
                   scan_counts = '{"read":2}'::jsonb,
                   last_counts = '{"read":9}'::jsonb
             where org_id = '{{world.World.Org:D}}' and connection_id = '{{world.Connection:D}}'
            """);
        var versionBefore = await ScalarAsync<int>(world, $"select version from public.tracker_sync where org_id = '{world.World.Org:D}' and connection_id = '{world.Connection:D}'");
        var nextBefore = await ScalarAsync<string>(world, $"select next_sync_at::text from public.tracker_sync where org_id = '{world.World.Org:D}' and connection_id = '{world.Connection:D}'");
        var expected = TrackerSelection.Of(Filter("team-2"));

        (await world.ImportAsync(new { resource_id = "team-2" })).Status.ShouldBe(HttpStatusCode.OK);

        var changed = await ScalarAsync<bool>(world, $$"""
            select exists(
                select 1
                  from public.tracker_sync
                 where org_id = '{{world.World.Org:D}}' and connection_id = '{{world.Connection:D}}'
                   and selection = '{{expected.Json.Replace("'", "''")}}'::jsonb
                   and selection_hash = '{{expected.Hash}}'
                   and scan_started_at is null and scan_cursor is null
                   and scan_pending = '[]'::jsonb and scan_counts = '{}'::jsonb
                   and last_counts = '{"read":9}'::jsonb
                   and next_sync_at::text = '{{nextBefore}}'
                   and version = {{versionBefore + 1}})
            """);
        changed.ShouldBeTrue();
    }

    [Fact]
    public async Task Import_TagsSeenItemsWithTheSelectionHash()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("S1"), Issue("B1", TrackerItemKind.Bug));
        var first = TrackerSelection.Of(Filter("team-1")).Hash;
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
        (await ItemHashesAsync(world)).ShouldBe([$"B1|{first}", $"S1|{first}"]);

        var second = TrackerSelection.Of(Filter("team-2")).Hash;
        world.Source.Pages[Start] = PageOf(null, Issue("S1"));
        (await world.ImportAsync(new { resource_id = "team-2" })).Status.ShouldBe(HttpStatusCode.OK);

        (await ItemHashesAsync(world)).ShouldBe([$"B1|{first}", $"S1|{second}"]);
    }

    [Fact]
    public async Task Import_RecordsOneRequirementAuditRowPerChangedId()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        var story = Issue("S1", TrackerItemKind.Story, null, "Body of S1.", "First criterion", "Second criterion");
        world.Source.Pages[Start] = PageOf(null, story, Issue("B1", TrackerItemKind.Bug));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);

        var ids = await ColumnAsync<Guid>(world, $"select id from public.requirement where org_id = '{world.World.Org:D}'");
        ids.Count.ShouldBe(3);
        var created = await RequirementAuditRowsAsync(world);
        created.Count.ShouldBe(3);
        var remaining = ids.Select(id => id.ToString("D", CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal);
        var actor = world.World.User.ToString("D", CultureInfo.InvariantCulture);
        foreach (var row in created)
        {
            var parts = row.Split('|');
            parts[1].ShouldBe("requirement");
            parts[2].ShouldBe("created");
            parts[3].ShouldBe("linear");
            parts[4].ShouldBe("team-1");
            parts[5].ShouldBe("user");
            parts[6].ShouldBe(actor);
            remaining.Remove(parts[0]).ShouldBeTrue();
        }

        remaining.ShouldBeEmpty();

        var storyId = await ScalarAsync<Guid>(
            world, $"select id from public.requirement where org_id = '{world.World.Org:D}' and external_ref = 'KEY-S1'");
        world.Source.Pages[Start] = PageOf(null, story with { Title = "Renamed story" }, Issue("B1", TrackerItemKind.Bug));
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);

        var updated = await RequirementAuditRowsAsync(world, "updated");
        updated.ShouldBe([$"{storyId:D}|requirement|updated|linear|team-1|user|{actor}"]);
    }

    private static TrackerImportFilter Filter(string resourceId) => new(resourceId, null, null, null, null, null, null);

    private static Task ExecuteAsync(TrackerImportWorld world, string sql) =>
        world.World.Fixture.ExecuteAsync(world.World.Database, sql);

    private static Task<T> ScalarAsync<T>(TrackerImportWorld world, string sql) =>
        world.World.Fixture.ScalarAsync<T>(world.World.Database, sql);

    private static Task<IReadOnlyList<T>> ColumnAsync<T>(TrackerImportWorld world, string sql) =>
        world.World.Fixture.ColumnAsync<T>(world.World.Database, sql);

    private static Task<string> SyncRowAsync(TrackerImportWorld world) =>
        ScalarAsync<string>(world, $"""
            select concat_ws('|', version, selection_hash, scan_started_at::text, scan_cursor, scan_pending::text,
                             scan_counts::text, last_counts::text, next_sync_at::text)
              from public.tracker_sync
             where org_id = '{world.World.Org:D}' and connection_id = '{world.Connection:D}'
            """);

    private static Task<IReadOnlyList<string>> ItemHashesAsync(TrackerImportWorld world) =>
        ColumnAsync<string>(world, $"""
            select provider_id || '|' || selection_hash
              from public.tracker_item
             where org_id = '{world.World.Org:D}' and provider_id in ('B1', 'S1')
             order by provider_id
            """);

    private static Task<IReadOnlyList<string>> RequirementAuditRowsAsync(TrackerImportWorld world, string? outcome = null) =>
        ColumnAsync<string>(world, $"""
            select object_id || '|' || object_type || '|' || (metadata->>'outcome') || '|' ||
                   (metadata->>'provider') || '|' || (metadata->>'resource_id') || '|' ||
                   actor_type || '|' || actor_id
              from public.audit_log
             where org_id = '{world.World.Org:D}' and action = 'tracker.requirement.write'
               and ({(outcome is null ? "true" : $"metadata->>'outcome' = '{outcome}'")})
             order by object_id
            """);
}
