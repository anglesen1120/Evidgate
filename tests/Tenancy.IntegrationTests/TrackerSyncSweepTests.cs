using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using static Tenancy.IntegrationTests.TrackerTestSupport;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The tracker sync sweep over the real database: the due definer queues only active, due, claimable connections,
/// the consent sweep removes only states more than a day past expiry, and the app role has no EXECUTE on either
/// definer while the sweep role does.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerSyncSweepTests
{
    private readonly PostgresTenancyFixture _fixture;

    public TrackerSyncSweepTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Sweep_QueuesOnlyDueActiveIdleConnections_AndIsIdempotent()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var clock = Clock();
        var due = await world.CreatedAsync(clock, NewConnection(world, project: world.Project));
        var notDue = await world.CreatedAsync(clock, NewConnection(world, project: world.OtherProject));
        var pReauth = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("reauth"));
        var pGone = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("gone"));
        var pRunning = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("running"));
        var pExpired = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("expired"));
        var reauth = await world.CreatedAsync(clock, NewConnection(world, project: pReauth));
        var gone = await world.CreatedAsync(clock, NewConnection(world, project: pGone));
        var running = await world.CreatedAsync(clock, NewConnection(world, project: pRunning));
        var expired = await world.CreatedAsync(clock, NewConnection(world, project: pExpired));

        await SeedSyncAsync(world, world.Project, due.Id, "now() - interval '1 minute'");
        await SeedSyncAsync(world, world.OtherProject, notDue.Id, "now() + interval '1 day'");
        await SeedSyncAsync(world, pReauth, reauth.Id, "now() - interval '1 minute'");
        await SeedSyncAsync(world, pGone, gone.Id, "now() - interval '1 minute'");
        await SeedSyncAsync(world, pRunning, running.Id, "now() - interval '1 minute'");
        await SeedSyncAsync(world, pExpired, expired.Id, "now() - interval '1 minute'");

        await world.Fixture.ExecuteAsync(world.Database, $"""
            update public.tracker_connection set state = 'needs_reauth' where id = '{reauth.Id:D}';
            update public.tracker_connection set state = 'disconnected', access_token_cipher = null, refresh_token_cipher = null, disconnected_at = now()
             where id = '{gone.Id:D}';
            """);
        await MarkRunningAsync(world, running.Id, "now() + interval '5 minutes'");
        await MarkRunningAsync(world, expired.Id, "now() - interval '1 minute'");

        var handler = BuildHandler(world);
        await handler.HandleAsync(new TrackerSyncSweepPayload(), null, TestContext.Current.CancellationToken);

        var queued = await world.Fixture.ColumnAsync<Guid>(
            world.Database,
            $"select (payload->>'connection_id')::uuid from public.outbox where org_id = '{world.Org:D}' and task_type = 'authoring_tracker_sync' order by 1");
        queued.OrderBy(id => id).ShouldBe(new[] { due.Id, expired.Id }.OrderBy(id => id).ToArray());
        (await StateAsync(world, due.Id)).ShouldBe("queued");
        (await TriggerAsync(world, due.Id)).ShouldBe("scheduled");
        (await StateAsync(world, expired.Id)).ShouldBe("queued");
        (await StateAsync(world, notDue.Id)).ShouldBe("idle");
        (await StateAsync(world, reauth.Id)).ShouldBe("idle");
        (await StateAsync(world, gone.Id)).ShouldBe("idle");
        (await StateAsync(world, running.Id)).ShouldBe("running");

        await handler.HandleAsync(new TrackerSyncSweepPayload(), null, TestContext.Current.CancellationToken);
        (await world.Fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.outbox where org_id = '{world.Org:D}' and task_type = 'authoring_tracker_sync'")).ShouldBe(2);
    }

    [Fact]
    public async Task Sweep_ConsentSweep_DeletesStatesExpiredMoreThanADay_AndKeepsFreshOnes()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var old = Guid.CreateVersion7();
        var near = Guid.CreateVersion7();
        var fresh = Guid.CreateVersion7();
        await world.Fixture.ExecuteAsync(world.Database, $"""
            insert into public.tracker_oauth_state (id, org_id, project_id, user_id, provider, state_hash, redirect_uri, expires_at, created_at)
            values
              ('{old:D}', '{world.Org:D}', '{world.Project:D}', '{world.User:D}', 'linear', decode(repeat('01', 32), 'hex'), 'https://app.example.test/cb', now() - interval '3 days', now() - interval '4 days'),
              ('{near:D}', '{world.Org:D}', '{world.Project:D}', '{world.User:D}', 'linear', decode(repeat('02', 32), 'hex'), 'https://app.example.test/cb', now() - interval '1 hour', now() - interval '1 day'),
              ('{fresh:D}', '{world.Org:D}', '{world.Project:D}', '{world.User:D}', 'linear', decode(repeat('03', 32), 'hex'), 'https://app.example.test/cb', now() + interval '10 minutes', now() - interval '1 minute');
            """);

        await BuildHandler(world).HandleAsync(new TrackerSyncSweepPayload(), null, TestContext.Current.CancellationToken);

        (await StateCountAsync(world, old)).ShouldBe(0);
        (await StateCountAsync(world, near)).ShouldBe(1);
        (await StateCountAsync(world, fresh)).ShouldBe(1);
    }

    [Fact]
    public async Task AppRole_CannotExecuteEitherDefiner_AndSweepRoleCan()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);

        await using var app = new NpgsqlConnection(_fixture.AppConnectionString(world.Database));
        await app.OpenAsync(TestContext.Current.CancellationToken);
        foreach (var sql in new[]
        {
            "select evidgate.tracker_sync_due(null::timestamptz, null::uuid, 1)",
            "select evidgate.tracker_consent_sweep(1)",
        })
        {
            await using var command = app.CreateCommand();
            command.CommandText = sql;
            var error = await Should.ThrowAsync<PostgresException>(
                () => command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
            error.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }

        foreach (var signature in new[]
        {
            "evidgate.tracker_sync_due(timestamptz,uuid,integer)",
            "evidgate.tracker_consent_sweep(integer)",
        })
        {
            (await world.Fixture.ScalarAsync<bool>(
                world.Database,
                $"select has_function_privilege('evidgate_worker_sched', '{signature}', 'EXECUTE')")).ShouldBeTrue();
        }

        await using var sweep = await new SweepRoleSource(_fixture, world.Database).OpenAsync(TestContext.Current.CancellationToken);
        await using var due = sweep.CreateCommand();
        due.CommandText = "select org_id from evidgate.tracker_sync_due(null::timestamptz, null::uuid, 1)";
        await using var reader = await due.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        reader.ShouldNotBeNull();
    }

    private TrackerSyncSweepTaskHandler BuildHandler(RequirementTestWorld world) =>
        new(
            new TrackerSyncSweepStore(new SweepRoleSource(_fixture, world.Database)),
            world.Api.Services.GetRequiredService<ITenantScopeFactory>(),
            world.Api.Services.GetRequiredService<ITrackerSyncRequestStore>(),
            world.Api.Services.GetRequiredService<IOutboxWriter>(),
            NullLogger<TrackerSyncSweepTaskHandler>.Instance);

    private static Task SeedSyncAsync(RequirementTestWorld world, Guid project, Guid connection, string nextSyncSql) =>
        world.Fixture.ExecuteAsync(world.Database, $"""
            insert into public.tracker_sync (org_id, project_id, connection_id, selection, selection_hash, next_sync_at)
            values ('{world.Org:D}', '{project:D}', '{connection:D}', jsonb_build_object('resource_id', 'team-1'),
                    'sha256:' || repeat('a', 64), {nextSyncSql})
            """);

    private static Task MarkRunningAsync(RequirementTestWorld world, Guid connection, string leaseSql) =>
        world.Fixture.ExecuteAsync(world.Database, $"""
            update public.tracker_sync
               set run_state = 'queued', run_id = '{Guid.CreateVersion7():D}', run_trigger = 'scheduled', lease_until = {leaseSql}
             where org_id = '{world.Org:D}' and connection_id = '{connection:D}';
            update public.tracker_sync set run_state = 'running'
             where org_id = '{world.Org:D}' and connection_id = '{connection:D}';
            """);

    private static Task<string> StateAsync(RequirementTestWorld world, Guid connection) =>
        world.Fixture.ScalarAsync<string>(
            world.Database,
            $"select run_state from public.tracker_sync where org_id = '{world.Org:D}' and connection_id = '{connection:D}'");

    private static Task<string> TriggerAsync(RequirementTestWorld world, Guid connection) =>
        world.Fixture.ScalarAsync<string>(
            world.Database,
            $"select run_trigger from public.tracker_sync where org_id = '{world.Org:D}' and connection_id = '{connection:D}'");

    private static Task<long> StateCountAsync(RequirementTestWorld world, Guid id) =>
        world.Fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.tracker_oauth_state where id = '{id:D}'");
}

/// <summary>Opens connections as the superuser switched to the sweep role, the way the Worker's sweep data source does.</summary>
internal sealed class SweepRoleSource(PostgresTenancyFixture fixture, string database) : IWorkerSchedDataSource
{
    public async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken = default)
    {
        var connection = await fixture.OpenSuperuserAsync(database);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "set role evidgate_worker_sched";
            await command.ExecuteNonQueryAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
