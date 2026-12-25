// The observed-evidence statement on runs with 20,000 events and no planner statistics, the state of a run reconciled
// before autovacuum has read what was just ingested: it must finish, and it must not compare events with events in a
// way whose cost depends on a row estimate. Plans are taken as the app role inside a tenant transaction, so the RLS
// predicates are part of what is planned.
using System.Globalization;
using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ReconcileRunTests
{
    /// <summary>The application's own command timeout: a reconcile statement that outlives it never completes.</summary>
    private const int ReconcileCommandTimeoutSeconds = 30;

    /// <summary>
    /// A CI run with 20,000 events, half of them starts nothing ever finishes: it reconciles without statistics, and
    /// once analyzed it reads the run through <c>event_run_producer_sequence_key</c>.
    /// </summary>
    [Fact]
    public async Task ObservedEventsAggregate_20kEvents_NoPerRowSubplanOnEvent()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(database: owned.Name);
        await KeepEventStatisticsAbsentAsync(world.Database);
        var runId = world.RunId;
        await SetRunStateAsync(world, runId, "collecting");
        await CloseSlotAsync(world, runId, Producer, declaredLastSequence: 20_000, declaredCount: 20_000);
        await StoreBulkMixedEventsAsync(world, runId, count: 20_000);

        // Twenty further runs of the same tenant with 20,000 events each, so this run's rows are 4.8 % of the table and
        // the planner chooses between the index and a sequential scan on selectivity, not on a tiny table.
        for (var index = 0; index < 20; index++)
        {
            var otherRunId = await RunRowSeeder.SeedRunAsync(_fixture, world.Database, world.Org);
            await IngestTestWorld.SeedSlotsAsync(_fixture, world.Database, world.Org, otherRunId, 1, boundOwnerId: null);
            await StoreBulkEventsAsync(world, otherRunId, count: 20_000);
        }

        (await world.CountAsync("event", $"org_id = '{world.Org:D}'")).ShouldBe(420_000);

        var outcome = await ReconcileAsync(world, runId);
        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared, Describe(outcome));
        AssertNoEventSelfJoin(await ExplainAsTenantAsync(world.Database, world.Org, runId));

        await _fixture.ExecuteAsync(world.Database, "analyze public.event");
        await _fixture.ExecuteAsync(world.Database, "analyze public.producer_slot");
        var plan = await ExplainAsTenantAsync(world.Database, world.Org, runId);

        AssertNoEventSelfJoin(plan);
        plan.ShouldContain("event_run_producer_sequence_key", customMessage: plan);
        Regex.IsMatch(plan, @"Seq Scan on (public\.)?event\b").ShouldBeFalse(plan);
    }

    /// <summary>
    /// An agent run whose 10,000 starts of lease 1 are each settled only by lease 2's higher attempt: the statement
    /// finishes without statistics and counts no start as unfinished.
    /// </summary>
    [Fact]
    public async Task ObservedEventsAggregate_TakeoverRun20kEventsWithoutStatistics_SettlesEveryStart()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts, database: owned.Name);
        await KeepEventStatisticsAbsentAsync(world.Database);
        var pool = await world.SeedPoolAsync(cap: 1);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        await world.SeedSlotAsync(run, shard);
        await StoreTakeoverEventsAsync(world, run, job, shard, count: 20_000);

        // Twenty CI runs of the same tenant, so the measured run is a small part of the table.
        for (var index = 0; index < 20; index++)
        {
            var other = await world.SeedRunAsync();
            await world.SeedSlotAsync(other, shard);
            await StoreTakeoverEventsAsync(world, other, jobId: null, shard, count: 20_000);
        }

        await using (var connection = new NpgsqlConnection(_fixture.AppConnectionString(world.Database)))
        {
            await using var command = await TenantCommandAsync(connection, world.Org, run, ReconcileSql.ObservedEvents);
            await using var reader = await command.ExecuteReaderAsync(Token);
            (await reader.ReadAsync(Token)).ShouldBeTrue("the run has one slot, so one row answers");
            reader.GetInt64(reader.GetOrdinal("unfinished_started_count")).ShouldBe(0);
        }

        AssertNoEventSelfJoin(await ExplainAsTenantAsync(world.Database, world.Org, run));
    }

    /// <summary>
    /// A join between the run's events and themselves turns into a nested loop when the row estimate is small; the
    /// materialized aggregate is computed once however many slots the outer side holds.
    /// </summary>
    private static void AssertNoEventSelfJoin(string plan)
    {
        plan.ShouldNotContain("Anti Join", customMessage: plan);
        plan.ShouldNotContain("SubPlan", customMessage: plan);
        plan.ShouldContain("CTE unfinished", customMessage: plan);
    }

    private Task KeepEventStatisticsAbsentAsync(string database) =>
        _fixture.ExecuteAsync(database, "alter table public.event set (autovacuum_enabled = false)");

    private async Task<string> ExplainAsTenantAsync(string database, Guid orgId, Guid runId)
    {
        await using var connection = new NpgsqlConnection(_fixture.AppConnectionString(database));
        await using var command = await TenantCommandAsync(
            connection, orgId, runId, "explain (format text) " + ReconcileSql.ObservedEvents);
        await using var reader = await command.ExecuteReaderAsync(Token);
        var lines = new List<string>();
        while (await reader.ReadAsync(Token))
        {
            lines.Add(reader.GetString(0));
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Opens the app-role connection, sets the tenant for the transaction and binds the statement.</summary>
    private static async Task<NpgsqlCommand> TenantCommandAsync(
        NpgsqlConnection connection, Guid orgId, Guid runId, string sql)
    {
        await connection.OpenAsync(Token);
        var transaction = await connection.BeginTransactionAsync(Token);
        await using (var tenant = new NpgsqlCommand(
            "select set_config('evidgate.org_id', @org, true)", connection, transaction))
        {
            tenant.Parameters.AddWithValue("org", orgId.ToString("D", CultureInfo.InvariantCulture));
            await tenant.ExecuteNonQueryAsync(Token);
        }

        var command = new NpgsqlCommand(sql, connection, transaction) { CommandTimeout = ReconcileCommandTimeoutSeconds };
        command.Parameters.AddWithValue("org_id", orgId);
        command.Parameters.AddWithValue("run_id", runId);
        return command;
    }

    /// <summary>
    /// Stores <paramref name="count"/> events of one producer in ONE statement, alternating <c>test.started</c> and
    /// <c>test.finished</c> so the unfinished lookup has both sides to plan over.
    /// </summary>
    private async Task StoreBulkMixedEventsAsync(IngestTestWorld world, Guid runId, long count)
    {
        await using var scope = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database));
        (await scope.ExecuteAsync(
            """
            insert into public.event
              (id, org_id, run_id, event_id, producer_id, sequence, execution_key, attempt_no, type,
               normalized_status, payload_hash)
            select gen_random_uuid(), @org_id, @run_id, gen_random_uuid(), @producer_id, s,
                   md5(s::text) || md5((s + 1)::text), 1,
                   case when s % 2 = 0 then 'test.started' else 'test.finished' end,
                   case when s % 2 = 0 then null else 'passed' end,
                   'sha256:' || md5(s::text) || md5((s + 1)::text)
              from generate_series(1, @count::bigint) as s
            """,
            ("org_id", world.Org),
            ("run_id", runId),
            ("producer_id", Producer),
            ("count", count))).ShouldBe((int)count);
        await scope.CommitAsync();
    }

    /// <summary>
    /// Stores <paramref name="count"/> events in one statement, two per test: a start at attempt 1 and a passing finish
    /// at attempt 2. With a job the start belongs to lease 1 and the finish to lease 2; without one they are CI events.
    /// </summary>
    private async Task StoreTakeoverEventsAsync(
        JobLeaseWorld world, Guid runId, Guid? jobId, string producerId, long count)
    {
        await using var scope = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database));
        (await scope.ExecuteAsync(
            """
            insert into public.event
              (id, org_id, run_id, event_id, producer_id, sequence, job_id, epoch, execution_key, attempt_no, type,
               normalized_status, payload_hash)
            select gen_random_uuid(), @org_id, @run_id, gen_random_uuid(), @producer_id, s,
                   nullif(@job_id, '')::uuid,
                   case when @job_id = '' then null when s % 2 = 1 then 1 else 2 end,
                   md5(((s + 1) / 2)::text) || md5(((s + 1) / 2)::text),
                   case when s % 2 = 1 then 1 else 2 end,
                   case when s % 2 = 1 then 'test.started' else 'test.finished' end,
                   case when s % 2 = 1 then null else 'passed' end,
                   'sha256:' || md5(s::text) || md5((s + 1)::text)
              from generate_series(1, @count::bigint) as s
            """,
            ("org_id", world.Org),
            ("run_id", runId),
            ("producer_id", producerId),
            ("job_id", jobId?.ToString("D") ?? string.Empty),
            ("count", count))).ShouldBe((int)count);
        await scope.CommitAsync();
    }
}
