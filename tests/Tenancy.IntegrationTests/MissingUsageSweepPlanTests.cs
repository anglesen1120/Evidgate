using Evidgate.Modules.Ingestion.Infrastructure.Persistence;
using Evidgate.Modules.Usage.Infrastructure.Persistence;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The missing-usage repair's two repeated reads at volume, explained as the app role under row security, before the
/// planner has statistics and after. Both times the batch keyset reads its partial index and the ledger probe answers
/// from the billing key's unique index; only with statistics does the keyset also walk the index in order. Without
/// them the planner may collect the range and sort it.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MissingUsageSweepPlanTests
{
    private const string KeysetIndex = "event_batch_org_accepted";
    private const string KeyIndex = "usage_ledger_entry_billing_key_key";
    private const int Page = 1000;

    private readonly PostgresTenancyFixture _fixture;

    public MissingUsageSweepPlanTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MissingUsageSweepReads_AtVolume_UseTheirIndexesBeforeAndAfterAnalyze()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await IngestTestWorld.StartAsync(
            _fixture, IngestTestWorld.Writer(), database: database.Name);
        await SeedAsync(world);

        await AssertPlansAsync(world, "before analyze", analyzed: false);
        await _fixture.ExecuteAsync(
            world.Database, "analyze public.event_batch; analyze public.usage_ledger_entry");
        await AssertPlansAsync(world, "after analyze", analyzed: true);
    }

    // A fifth of the batches and a tenth of the ledger rows are the swept organization's; the rest belong to others, so
    // the tenant predicate is selective. Triggers and foreign keys are off for the bulk insert only.
    private Task SeedAsync(IngestTestWorld world) =>
        _fixture.ExecuteAsync(
            world.Database,
            $"""
            alter table public.event_batch set (autovacuum_enabled = false);
            alter table public.usage_ledger_entry set (autovacuum_enabled = false);
            set session_replication_role = replica;
            insert into public.event_batch
              (id, org_id, run_id, producer_id, event_count, bytes_in, bytes_expanded, accepted, duplicate,
               request_id, created_at)
            select uuidv7(),
                   case when g % 5 = 0 then '{world.Org:D}'::uuid else md5('org' || (g % 40))::uuid end,
                   '{world.RunId:D}'::uuid, 'shard-1', 1, 1, 1, case when g % 10 = 0 then 0 else 1 end, 0, 'plan',
                   now() - g * interval '10 seconds'
              from generate_series(1, 100000) g;
            insert into public.usage_ledger_entry
              (id, org_id, metric, quantity, unit, period, billing_key, occurred_at)
            select uuidv7(),
                   case when g % 10 = 0 then '{world.Org:D}'::uuid else md5('org' || (g % 40))::uuid end,
                   'results', 1, 'batch', '2026-01', 'batch:' || g || ':event', now()
              from generate_series(1, 100000) g;
            set session_replication_role = origin;
            """);

    private async Task AssertPlansAsync(IngestTestWorld world, string stage, bool analyzed)
    {
        await using var connection = new NpgsqlConnection(_fixture.AppConnectionString(world.Database));
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await using (var set = new NpgsqlCommand("select set_config('evidgate.org_id', @org, true)", connection, transaction))
        {
            set.Parameters.AddWithValue("org", world.Org.ToString("D"));
            await set.ExecuteScalarAsync(Token);
        }

        await using var keyset = new NpgsqlCommand(
            "explain (format json) " + MeterEventBatchStore.ListAcceptedSql, connection, transaction);
        keyset.Parameters.AddWithValue("org_id", world.Org);
        keyset.Parameters.AddWithValue("after_created_at", DateTimeOffset.UtcNow.AddDays(-30));
        keyset.Parameters.AddWithValue("after_id", Guid.Empty);
        keyset.Parameters.AddWithValue("created_before", DateTimeOffset.UtcNow.AddHours(-1));
        keyset.Parameters.AddWithValue("limit", Page);
        var list = await ExplainAsync(keyset, $"keyset {stage}");

        list.Indexes.ShouldContain(KeysetIndex, list.Json);
        list.Nodes.ShouldNotContain("Seq Scan", list.Json);
        if (analyzed)
        {
            list.Nodes.ShouldNotContain("Sort", list.Json);
        }

        await using var probe = new NpgsqlCommand(
            "explain (format json) " + MissingUsageSweepStore.BilledKeysSql, connection, transaction);
        probe.Parameters.AddWithValue("org_id", world.Org);
        probe.Parameters.AddWithValue(
            "billing_keys", Enumerable.Range(1, Page).Select(index => $"batch:{index * 10}:event").ToArray());
        var keys = await ExplainAsync(probe, $"ledger probe {stage}");

        keys.Indexes.ShouldContain(KeyIndex, keys.Json);
        keys.Nodes.ShouldNotContain("Seq Scan", keys.Json);
    }

    private static async Task<(string Json, List<string> Nodes, List<string> Indexes)> ExplainAsync(
        NpgsqlCommand command,
        string label)
    {
        var json = (string)(await command.ExecuteScalarAsync(Token))!;
        TestContext.Current.TestOutputHelper?.WriteLine($"{label}: {json}");
        var (nodes, indexes) = ListRunsIndexPlanTests.PlanNodes(json);

        return (json, nodes, indexes);
    }
}
