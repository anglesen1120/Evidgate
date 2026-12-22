using System.Net;
using System.Text.Json;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Manual sync requests over the real host: a scheduled run already queued or running is never doubled, and a
/// manual request waits out the wait a throttling finish stored in <c>next_sync_at</c>.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerSyncNowThrottleTests
{
    private readonly PostgresTenancyFixture _fixture;

    public TrackerSyncNowThrottleTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task SyncNow_WhileAScheduledRunIsQueuedOrRunning_AnswersTheCurrentStatusAndQueuesNothing()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        var runId = Guid.CreateVersion7();
        await SeedSyncAsync(world, $"""
            'idle', null, null, null, now() - interval '1 minute', null, null, null
            """);
        // The row guard allows a queued run only as a claim of an idle row, never as an insert.
        await world.World.Fixture.ExecuteAsync(
            world.World.Database,
            $"""
             update public.tracker_sync
                set run_state = 'queued', run_id = '{runId:D}', run_trigger = 'scheduled',
                    lease_until = now() + interval '15 minutes'
              where org_id = '{world.World.Org:D}' and connection_id = '{world.Connection:D}'
             """);

        var queued = await SyncNowAsync(world);

        queued.Status.ShouldBe(HttpStatusCode.Accepted);
        queued.Text("state").ShouldBe("queued");
        queued.Text("trigger").ShouldBe("scheduled");
        (await OutboxCountAsync(world)).ShouldBe(0);
        await ShouldBeRowAsync(world, "queued", "scheduled", runId);

        await world.World.Fixture.ExecuteAsync(
            world.World.Database,
            $"""
             update public.tracker_sync set run_state = 'running'
              where org_id = '{world.World.Org:D}' and connection_id = '{world.Connection:D}'
             """);
        var running = await SyncNowAsync(world);

        running.Status.ShouldBe(HttpStatusCode.Accepted);
        running.Text("state").ShouldBe("running");
        running.Text("trigger").ShouldBe("scheduled");
        (await OutboxCountAsync(world)).ShouldBe(0);
        await ShouldBeRowAsync(world, "running", "scheduled", runId);
    }

    [Fact]
    public async Task SyncNow_AfterAThrottledFinish_WaitsForNextSyncAt_ThenClaimsOnceItHasPassed()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        await SeedSyncAsync(world, $"""
            'idle', null, null, null, now() + interval '20 minutes', 'partial', 'throttled', now()
            """);

        var waiting = await SyncNowAsync(world);

        waiting.Status.ShouldBe(HttpStatusCode.Accepted);
        waiting.Text("state").ShouldBe("idle");
        waiting.Body.GetProperty("trigger").ValueKind.ShouldBe(JsonValueKind.Null);
        waiting.Text("last_reason").ShouldBe("throttled");
        waiting.Body.GetProperty("next_sync_at").ValueKind.ShouldBe(JsonValueKind.String);
        (await OutboxCountAsync(world)).ShouldBe(0);
        await ShouldBeRowAsync(world, "idle", null, null);

        await world.World.Fixture.ExecuteAsync(
            world.World.Database,
            $"""
             update public.tracker_sync set next_sync_at = now() - interval '1 minute'
              where org_id = '{world.World.Org:D}' and connection_id = '{world.Connection:D}'
             """);
        var claimed = await SyncNowAsync(world);

        claimed.Status.ShouldBe(HttpStatusCode.Accepted);
        claimed.Text("state").ShouldBe("queued");
        claimed.Text("trigger").ShouldBe("manual");
        (await OutboxCountAsync(world)).ShouldBe(1);
        (await RunIdAsync(world)).ShouldNotBe(Guid.Empty);
    }

    private static Task SeedSyncAsync(TrackerImportWorld world, string claimValues) =>
        world.World.Fixture.ExecuteAsync(world.World.Database, $"""
            insert into public.tracker_sync
                (org_id, project_id, connection_id, selection, selection_hash,
                 run_state, run_id, run_trigger, lease_until, next_sync_at, last_outcome, last_reason, last_finished_at, last_counts)
            values ('{world.World.Org:D}', '{world.World.Project:D}', '{world.Connection:D}', jsonb_build_object('resource_id', 'team-1'),
                    'sha256:' || repeat('a', 64), {claimValues}, jsonb_build_object())
            """);

    private static async Task ShouldBeRowAsync(TrackerImportWorld world, string state, string? trigger, Guid? runId)
    {
        var row = await world.World.Fixture.ScalarAsync<string>(
            world.World.Database,
            $"""
             select concat_ws('|', run_state, coalesce(run_trigger, '-'), coalesce(run_id::text, '-'))
               from public.tracker_sync
              where org_id = '{world.World.Org:D}' and connection_id = '{world.Connection:D}'
             """);
        row.ShouldBe($"{state}|{trigger ?? "-"}|{runId?.ToString("D") ?? "-"}");
    }

    private static async Task<long> OutboxCountAsync(TrackerImportWorld world, Guid? connection = null) =>
        await world.World.Fixture.ScalarAsync<long>(
            world.World.Database,
            $"select count(*) from public.outbox where org_id = '{world.World.Org:D}' and task_type = 'authoring_tracker_sync'"
            + $" and payload->>'connection_id' = '{(connection ?? world.Connection):D}'");

    private static Task<Guid> RunIdAsync(TrackerImportWorld world) =>
        world.World.Fixture.ScalarAsync<Guid>(
            world.World.Database,
            $"select run_id from public.tracker_sync where org_id = '{world.World.Org:D}' and connection_id = '{world.Connection:D}'");

    private static Task<ApiAnswer> SyncNowAsync(TrackerImportWorld world) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.World.Project}/tracker-connections/{world.Connection}/sync",
            world.Admin,
            idempotencyKey: NewKey());
}
