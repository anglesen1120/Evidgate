// What the freshness facts cost the decision read: the statement set does not grow with the component count, and the
// p95 and plans of the two added statements are written to the test output.
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Evidgate.Modules.Policy.Infrastructure.Persistence;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FreshnessSeed;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class ReleaseFreshnessCostTests
{
    private const int FewComponents = 3;
    private const int ManyComponents = 100;
    private const int TimedReads = 40;

    private readonly PostgresTenancyFixture _fixture;
    private readonly ITestOutputHelper _output;

    public ReleaseFreshnessCostTests(PostgresTenancyFixture fixture, ITestOutputHelper output) =>
        (_fixture, _output) = (fixture, output);

    [Fact]
    public async Task DecisionRead_IssuesTheSameStatements_ForThreeAndAHundredComponents()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await RunCreationTests.StartAsync(_fixture, database: database.Name);
        var policy = await ReleaseAggregationTests.PolicyAsync(_fixture, world, 'c');
        var few = await JudgedReleaseAsync(world, policy, "few", FewComponents);
        var many = await JudgedReleaseAsync(world, policy, "many", ManyComponents);
        await ReadReleaseAsync(world, few);
        await ReadReleaseAsync(world, many);

        world.Api.Statements.Clear();
        var fewAnswer = await ReadReleaseAsync(world, few);
        var fewStatements = RunDecisionApiTests.WorkStatements(world.Api.Statements.Snapshot());
        world.Api.Statements.Clear();
        var manyAnswer = await ReadReleaseAsync(world, many);
        var manyStatements = RunDecisionApiTests.WorkStatements(world.Api.Statements.Snapshot());

        AssertEveryComponentDescribed(fewAnswer, FewComponents);
        AssertEveryComponentDescribed(manyAnswer, ManyComponents);
        manyStatements.ShouldBe(fewStatements, "the component count never changes the statement set");
        fewStatements.Count(s => s.Contains("public.evidence_revision", StringComparison.Ordinal)).ShouldBe(1);
        fewStatements.Count(s => s.Contains("public.evaluation", StringComparison.Ordinal)).ShouldBe(1);

        await WriteLatencyAsync(world, many);
        await WritePlansAsync(world, many, manyAnswer);
    }

    private static void AssertEveryComponentDescribed(ApiAnswer answer, int count)
    {
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var components = answer.Body.GetProperty("components").EnumerateArray().ToList();
        components.Count.ShouldBe(count);
        foreach (var component in components)
        {
            var served = Served(answer, component.GetProperty("component_id").GetString()!);
            served.State.ShouldBe("current");
            served.PolicyHash.ShouldBe(Hash('a'));
            served.EvidenceAt.ShouldNotBeNull();
            served.LateUntil.ShouldNotBeNull();
        }
    }

    /// <summary>A release of <paramref name="count"/> components, each with its own finished and judged run.</summary>
    private async Task<Guid> JudgedReleaseAsync(RunCreationTests.World world, Guid policy, string name, int count)
    {
        var keys = Enumerable.Range(0, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"c{i:000}")).ToArray();
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, name, "active", [.. keys.Select(key => (key, 'a'))]);
        var seeded = $"(select key, md5('{release}' || key)::uuid as run_id from unnest(array['{string.Join("','", keys)}']) as key) s";
        await _fixture.ExecuteAsync(
            world.Database,
            $$"""
            set session_replication_role = replica;
            insert into public.run (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id,
                                    components, state, completed_at, collection_deadline_at, late_window_minutes,
                                    ref_kind, ref_name)
            select s.run_id, '{{world.Org}}', '{{world.Project}}', '{{world.ManifestId}}', '{{world.SuiteRevision}}',
                   '{{world.EnvironmentRevision}}', jsonb_build_object(s.key, '{{Hash('a')}}'), 'complete', now(),
                   now() + interval '1 day', 1440, 'branch', 'freshness-' || s.key
              from {{seeded}};
            insert into public.release_run (id, org_id, release_id, run_id, component_key)
            select gen_random_uuid(), '{{world.Org}}', '{{release}}', s.run_id, s.key from {{seeded}};
            insert into public.evidence_revision
              (id, org_id, run_id, revision_no, completeness, outcome, event_watermark, manifest_hash)
            select gen_random_uuid(), '{{world.Org}}', s.run_id, 1, 'complete', 'all_passed', 0, '{{Hash('e')}}'
              from {{seeded}};
            insert into public.evaluation
              (id, org_id, run_id, evidence_revision, policy_revision_id, policy_hash, manifest_hash, completeness,
               missing, outcome, decision, reasons, evaluator_version, mode, exceptions_hash, exceptions_as_of)
            select gen_random_uuid(), '{{world.Org}}', s.run_id, 1, '{{policy}}', '{{Hash('a')}}', '{{Hash('e')}}',
                   'complete', '{}', 'all_passed', 'PASS', '{}', '1.0.0', 'live', '{{Hash('f')}}', now()
              from {{seeded}};
            """);
        await ReleaseAggregationTests.AggregateAsync(world, release);

        return release;
    }

    private async Task WriteLatencyAsync(RunCreationTests.World world, Guid release)
    {
        var milliseconds = new double[TimedReads];
        for (var i = 0; i < TimedReads; i++)
        {
            var started = Stopwatch.GetTimestamp();
            (await ReadReleaseAsync(world, release)).Status.ShouldBe(HttpStatusCode.OK);
            milliseconds[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }

        Array.Sort(milliseconds);
        var p95 = milliseconds[(int)Math.Ceiling(TimedReads * 0.95) - 1];
        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"decision read, {ManyComponents} components, {TimedReads} reads: p95 {p95:F1} ms"));
    }

    /// <summary>
    /// Explains both statements as the app role beside other rows, so the planner is not choosing for an empty table,
    /// and checks that each answers one row per component.
    /// </summary>
    private async Task WritePlansAsync(RunCreationTests.World world, Guid release, ApiAnswer answer)
    {
        await _fixture.ExecuteAsync(
            world.Database,
            $$"""
            set session_replication_role = replica;
            insert into public.evidence_revision
              (id, org_id, run_id, revision_no, completeness, outcome, event_watermark, manifest_hash)
            select gen_random_uuid(), '{{world.Org}}', gen_random_uuid(), 1, 'complete', 'all_passed', 0, '{{Hash('e')}}'
              from generate_series(1, 20000);
            insert into public.evaluation
              (id, org_id, run_id, evidence_revision, policy_revision_id, policy_hash, manifest_hash, completeness,
               missing, outcome, decision, reasons, evaluator_version, mode, exceptions_hash, exceptions_as_of)
            select gen_random_uuid(), '{{world.Org}}', gen_random_uuid(), 1, gen_random_uuid(), '{{Hash('b')}}',
                   '{{Hash('e')}}', 'complete', '{}', 'all_passed', 'PASS', '{}', '1.0.0', 'live', '{{Hash('f')}}', now()
              from generate_series(1, 20000);
            analyze public.run; analyze public.evidence_revision; analyze public.evaluation; analyze public.release_component;
            """);
        var uses = JsonSerializer.Serialize(answer.Body.GetProperty("components").EnumerateArray().Select(component => new
        {
            run_id = component.GetProperty("run_id").GetGuid(),
            component_key = component.GetProperty("component_id").GetString(),
            evidence_revision = component.GetProperty("evidence_revision").GetInt32(),
        }));

        await ExplainAsync(world, "evidence facts", EvidenceFreshnessSql.Facts, command =>
        {
            command.Parameters.AddWithValue("org_id", world.Org);
            command.Parameters.AddWithValue("release_id", release);
            command.Parameters.AddWithValue("uses", uses);
        });
        await ExplainAsync(world, "evaluations of revisions", ReleaseDecisionSql.EvaluationsOfRevisions, command =>
        {
            command.Parameters.AddWithValue("org_id", world.Org);
            command.Parameters.AddWithValue("keys", uses);
        });
    }

    private async Task ExplainAsync(RunCreationTests.World world, string label, string sql, Action<NpgsqlCommand> bind)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(_fixture.AppConnectionString(world.Database));
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var scope = new NpgsqlCommand("select set_config('evidgate.org_id', @org, true)", connection, transaction))
        {
            scope.Parameters.AddWithValue("org", world.Org.ToString());
            await scope.ExecuteScalarAsync(cancellationToken);
        }

        _output.WriteLine($"EXPLAIN {label}:");
        await using (var explain = new NpgsqlCommand("explain (analyze, buffers) " + sql, connection, transaction))
        {
            bind(explain);
            await using var lines = await explain.ExecuteReaderAsync(cancellationToken);
            while (await lines.ReadAsync(cancellationToken))
            {
                _output.WriteLine(lines.GetString(0));
            }
        }

        await using var statement = new NpgsqlCommand(sql, connection, transaction);
        bind(statement);
        await using var rows = await statement.ExecuteReaderAsync(cancellationToken);
        var count = 0;
        while (await rows.ReadAsync(cancellationToken))
        {
            count++;
        }

        count.ShouldBe(ManyComponents, label);
    }
}
