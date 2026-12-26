using Evidgate.Modules.Healing.Application;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class HealingCandidateReadTests
{
    private const int PlanRows = 100_000;

    /// <summary>
    /// Both list statements must stream a page from their index, without sorting or scanning the table, with no
    /// statistics and with them. A database of its own with autovacuum off keeps each state what it claims to be.
    /// </summary>
    [Fact]
    public async Task candidate_list_pages_stream_from_the_project_indexes()
    {
        await using var owned = await fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(owned.Name);
        await fixture.ExecuteAsync(world.Database, "alter table public.healing_candidate set (autovacuum_enabled = false)");
        var seeded = await SeedAsync(world, Base);
        await fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.healing_candidate
              (id, org_id, project_id, incident_id, strategy, candidate_hash, base_script_revision, base_content_hash,
               context_hash, rule_version, step_no, old_locator, new_locator, patch_artifact_id, uniqueness, confidence,
               expires_at, created_at)
            select gen_random_uuid(), org_id, project_id, incident_id, strategy, 'sha256:' || md5(g::text) || md5('x' || g::text),
                   base_script_revision, base_content_hash, context_hash, rule_version, step_no, old_locator, new_locator,
                   patch_artifact_id, uniqueness, confidence, expires_at, created_at + g * interval '1 second'
              from public.healing_candidate cross join generate_series(1, {PlanRows}) g
             where id = '{seeded.Candidates[0]:D}';
            update public.healing_candidate set state = 'rejected'
             where org_id = '{world.Org:D}' and extract(epoch from created_at)::bigint % 40 = 0;
            """);

        await ExplainAllAsync(world, "without statistics");
        await fixture.ExecuteAsync(world.Database, "analyze public.healing_candidate");
        await ExplainAllAsync(world, "analyzed");
    }

    private async Task ExplainAllAsync(World world, string statistics)
    {
        await using var connection = new NpgsqlConnection(fixture.AppConnectionString(world.Database));
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("select set_config('evidgate.org_id', @org, true)", connection, transaction))
        {
            scope.Parameters.AddWithValue("org", world.Org.ToString());
            await scope.ExecuteScalarAsync(Ct);
        }

        foreach (var (sql, index) in new[]
        {
            (HealingCandidateSql.FirstPage, "healing_candidate_project_list"),
            (HealingCandidateSql.NextPage, "healing_candidate_project_list"),
            (HealingCandidateSql.FirstPageByState, "healing_candidate_project_state"),
            (HealingCandidateSql.NextPageByState, "healing_candidate_project_state"),
        })
        {
            await using var explain = new NpgsqlCommand("explain (format json) " + sql, connection, transaction);
            explain.Parameters.AddWithValue("org_id", world.Org);
            explain.Parameters.AddWithValue("project_id", world.Project);
            explain.Parameters.AddWithValue("take", 51);
            if (sql.Contains("@state", StringComparison.Ordinal))
            {
                explain.Parameters.AddWithValue("state", "rejected");
            }

            if (sql.Contains("@cursor_id", StringComparison.Ordinal))
            {
                explain.Parameters.AddWithValue("cursor_created_at", Base.AddSeconds(PlanRows / 2));
                explain.Parameters.AddWithValue("cursor_id", Guid.CreateVersion7());
            }

            var plan = (string)(await explain.ExecuteScalarAsync(Ct))!;
            TestContext.Current.TestOutputHelper?.WriteLine($"{statistics}, {index}: {plan}");
            var nodes = PlanJson.Nodes(plan);
            PlanJson.UsesIndex(nodes, index).ShouldBeTrue(plan);
            PlanJson.ScansSequentially(nodes, "healing_candidate").ShouldBeFalse(plan);
            PlanJson.SortsScanOf(plan, "healing_candidate").ShouldBeFalse(plan);
        }
    }
}
