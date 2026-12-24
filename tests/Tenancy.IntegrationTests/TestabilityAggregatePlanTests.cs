using System.Globalization;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The testability aggregate at 2,000 cases of the project among 40,000 of a sibling project, with 10,000 scripts
/// of the project and 40,000 of the sibling: EXPLAIN (ANALYZE) must reach the newest script of each case through the
/// case index, never a sequential scan of the script table. On failure the whole plan is the message.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TestabilityAggregatePlanTests(PostgresTenancyFixture fixture)
{
    private const string Hash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly Guid Org = Guid.Parse("01980000-0000-7000-8000-000000000001");
    private static readonly Guid Member = Guid.Parse("01980000-0000-7000-8000-000000000002");
    private static readonly Guid Project = Guid.Parse("01980000-0000-7000-8000-000000000003");
    private static readonly Guid SiblingProject = Guid.Parse("01980000-0000-7000-8000-000000000004");

    [Fact]
    public async Task Aggregate_TwoThousandCasesAndTenThousandScripts_UsesTheCaseIndex()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await SeedAsync(database.Name, project: Project, cases: 2000, scriptsPerCase: 5);
        await SeedAsync(database.Name, project: SiblingProject, cases: 40_000, scriptsPerCase: 1);

        // A bulk load leaves no statistics until autovacuum runs; the plan under test is the one a settled table gets.
        await fixture.ExecuteAsync(database.Name, "analyze public.manual_test_case; analyze public.generated_script;");

        await using var connection = new NpgsqlConnection(fixture.AppConnectionString(database.Name));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var set = new NpgsqlCommand("select set_config('evidgate.org_id', @org, true)", connection, transaction))
        {
            set.Parameters.AddWithValue("org", Org.ToString("D", CultureInfo.InvariantCulture));
            await set.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        }

        string plan;
        await using (var command = new NpgsqlCommand("explain (analyze, buffers, format json) " + TestabilitySql.Aggregate, connection, transaction))
        {
            command.Parameters.AddWithValue("org_id", Org);
            command.Parameters.AddWithValue("project_id", Project);
            plan = (string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
        }

        var (nodeTypes, indexNames) = ListRunsIndexPlanTests.PlanNodes(plan);
        indexNames.ShouldContain("generated_script_case_newest_idx", "the case index serves the newest script per case; plan:\n" + plan);
        nodeTypes.ShouldNotContain("Seq Scan", "no sequential scan of the script table; plan:\n" + plan);
    }

    /// <summary>Seeds one org and one checklist tree, then the project's cases and scripts in bulk.</summary>
    private async Task SeedAsync(string database, Guid project, int cases, int scriptsPerCase)
    {
        var node = Guid.CreateVersion7();
        var item = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            database,
            $$"""
            insert into public.organization (id, name, slug) values ('{{Org:D}}', 'Plan', 'plan-{{Org.ToString("N", CultureInfo.InvariantCulture)[..8]}}')
              on conflict (id) do nothing;
            insert into public.membership (id, org_id, invited_email)
              values ('{{Member:D}}', '{{Org:D}}', 'plan-{{Member.ToString("N", CultureInfo.InvariantCulture)[..8]}}@example.test')
              on conflict (id) do nothing;
            insert into public.project (id, org_id, name, slug)
              values ('{{project:D}}', '{{Org:D}}', 'P', 'plan-{{project.ToString("N", CultureInfo.InvariantCulture)}}');
            insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position)
              values ('{{node:D}}', '{{Org:D}}', '{{project:D}}', null, 'module', 'Node', 0);
            insert into public.checklist_item
              (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
              values ('{{item:D}}', '{{Org:D}}', '{{project:D}}', '{{node:D}}', 'Item', 'high', 'active', 'manual', 0);
            insert into public.manual_test_case
              (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
            select gen_random_uuid(), '{{Org:D}}', '{{project:D}}', '{{item:D}}',
                   'PLN-' || lpad(g::text, 6, '0'), 'Case', '{}'::jsonb, 'high', 'approved', 'manual'
              from generate_series(1, {{cases}}) g;
            insert into public.generated_script
              (id, org_id, project_id, manual_test_case_id, manual_case_version_no, environment_name,
               environment_url_hash, state, content, content_hash, lint_state,
               bound_count, unbound_count, not_applicable_count, created_by)
            select gen_random_uuid(), c.org_id, c.project_id, c.id, c.version, 'staging',
                   '{{Hash}}', 'draft', 'body', '{{Hash}}', 'unavailable',
                   (g % 7) + 1, g % 5, g % 2, '{{Member:D}}'
              from public.manual_test_case c
              cross join generate_series(1, {{scriptsPerCase}}) g
             where c.org_id = '{{Org:D}}' and c.project_id = '{{project:D}}';
            """);
    }
}
