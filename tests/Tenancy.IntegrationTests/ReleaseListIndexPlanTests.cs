// The access paths of the release list as PostgreSQL plans them, explained from the production statements with their
// real parameters on a database holding 10 000 releases of the project.
using System.Text.Json;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Evidgate.Modules.Policy.Infrastructure.Persistence;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Plan pins of the release list page and the Policy batch read that decorates it.</summary>
[Trait("Category", "Docker")]
public sealed class ReleaseListIndexPlanTests
{
    private const string Empty = "{}";

    private readonly PostgresTenancyFixture _fixture;

    public ReleaseListIndexPlanTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task ReleaseListPages_UseTheProjectIndexWithoutSort()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await RunCreationTests.StartAsync(_fixture, database: database.Name);
        var releases = await SeedReleasesAsync(world);
        var cursorAt = DateTimeOffset.Parse("2026-01-01T01:23:20Z", System.Globalization.CultureInfo.InvariantCulture);

        var first = await ExplainAsync(database.Name, world, ReleaseSql.ReleasesFirstPage, command =>
        {
            command.Parameters.AddWithValue("org_id", world.Org);
            command.Parameters.AddWithValue("project_id", world.Project);
            command.Parameters.AddWithValue("limit", 50);
        });
        var next = await ExplainAsync(database.Name, world, ReleaseSql.ReleasesNextPage, command =>
        {
            command.Parameters.AddWithValue("org_id", world.Org);
            command.Parameters.AddWithValue("project_id", world.Project);
            command.Parameters.AddWithValue("limit", 50);
            command.Parameters.AddWithValue("cursor_created_at", cursorAt);
            command.Parameters.AddWithValue("cursor_id", releases[^1]);
        });

        foreach (var plan in new[] { first, next })
        {
            plan.Indexes.ShouldContain("release_project_idx");
            plan.NodeTypes.ShouldNotContain(type => type.Contains("Sort", StringComparison.Ordinal), "the index order is the read order");
            plan.SeqScans.ShouldNotContain("release");
        }
    }

    [Fact]
    public async Task ReleaseDecisionBatch_UsesTheReleaseCreatedIndexWithoutSort()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await RunCreationTests.StartAsync(_fixture, database: database.Name);
        var releases = await SeedReleasesAsync(world);

        var plan = await ExplainAsync(database.Name, world, ReleaseDecisionSql.LatestOfReleases, command =>
        {
            command.Parameters.AddWithValue("org_id", world.Org);
            command.Parameters.AddWithValue("ids", releases.Take(3).ToArray());
        });

        plan.Indexes.ShouldContain("release_decision_release_created_idx");
        plan.NodeTypes.ShouldNotContain(type => type.Contains("Sort", StringComparison.Ordinal), "the lateral probe reads the index order");
        plan.SeqScans.ShouldNotContain("release_decision");
    }

    /// <summary>
    /// Ten thousand releases of the project, each with one component, and a stored decision history beside them.
    /// Triggers and foreign keys are off for the load because the plan only depends on row counts and statistics.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> SeedReleasesAsync(RunCreationTests.World world)
    {
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var third = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            set session_replication_role = replica;
            insert into public.release (id, org_id, project_id, name, state, created_by, created_at)
            select case g when 1 then '{first}'::uuid when 2 then '{second}'::uuid when 3 then '{third}'::uuid
                           else gen_random_uuid() end,
                   '{world.Org:D}', '{world.Project:D}', 'bulk-release-' || g, 'active', 'seed',
                   timestamptz '2026-01-01T00:00:00Z' + g * interval '10 seconds'
              from generate_series(1, 10000) g;
            insert into public.release_component (id, org_id, release_id, component_key, digest, environment_revision_id)
            select gen_random_uuid(), '{world.Org:D}', r.id, 'web', 'sha256:' || repeat('a', 64),
                   '{world.EnvironmentRevision:D}'
              from public.release r where r.project_id = '{world.Project:D}';
            insert into public.release_decision
              (id, org_id, release_id, policy_revision_id, component_evaluations, completeness, decision, reasons, inputs_hash, created_at)
            select gen_random_uuid(), '{world.Org:D}', case when g <= 3 then r.id else gen_random_uuid() end,
                   gen_random_uuid(), '[]'::jsonb, 'incomplete', 'INCONCLUSIVE', '{Empty}',
                   'sha256:' || lpad(to_hex(g), 64, '0'), now() - make_interval(secs => g)
              from generate_series(1, 30000) g
             cross join lateral (select id from public.release r
                                  where r.project_id = '{world.Project:D}'
                                  order by r.created_at desc, r.id desc limit 1) r;
            analyze public.release; analyze public.release_component; analyze public.release_decision;
            """);

        return [first, second, third];
    }

    private async Task<Plan> ExplainAsync(string database, RunCreationTests.World world, string sql, Action<NpgsqlCommand> bind)
    {
        await using var connection = new NpgsqlConnection(_fixture.AppConnectionString(database));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var set = new NpgsqlCommand("select set_config('evidgate.org_id', @org, true)", connection, transaction))
        {
            set.Parameters.AddWithValue("org", world.Org.ToString());
            await set.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        }

        await using var command = new NpgsqlCommand("explain (format json) " + sql, connection, transaction);
        bind(command);
        var json = (string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
        using var document = JsonDocument.Parse(json);
        var plan = new Plan();
        Walk(document.RootElement[0].GetProperty("Plan"), plan);

        return plan;
    }

    private static void Walk(JsonElement node, Plan plan)
    {
        var type = node.GetProperty("Node Type").GetString()!;
        plan.NodeTypes.Add(type);
        if (node.TryGetProperty("Index Name", out var index))
        {
            plan.Indexes.Add(index.GetString()!);
        }

        if (type == "Seq Scan" && node.TryGetProperty("Relation Name", out var relation))
        {
            plan.SeqScans.Add(relation.GetString()!);
        }

        if (node.TryGetProperty("Plans", out var children))
        {
            foreach (var child in children.EnumerateArray())
            {
                Walk(child, plan);
            }
        }
    }

    private sealed class Plan
    {
        internal List<string> NodeTypes { get; } = [];

        internal List<string> Indexes { get; } = [];

        internal List<string> SeqScans { get; } = [];
    }
}
