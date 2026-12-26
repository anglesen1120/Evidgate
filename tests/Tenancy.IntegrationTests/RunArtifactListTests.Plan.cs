using System.Net;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class RunArtifactListTests
{
    /// <summary>
    /// 10,000 files of one run beside 10,000 of another: the handler's own first and later page statements, run as
    /// the application role under row security, read in index order. The plans are printed.
    /// </summary>
    [Fact]
    public async Task List_TenThousandFiles_PageReadsThroughTheRunPageIndex()
    {
        await using var world = await StartAsync(BothViewers);
        await SeedManyAsync(world, world.Run, 10_000);
        await SeedManyAsync(
            world, await RunRowSeeder.SeedRunAsync(_fixture, world.Database, world.Org, projectId: world.Project), 10_000);
        await _fixture.ExecuteAsync(
            world.Database, "analyze public.artifact; analyze public.project; analyze public.artifact_kind_policy");

        var answer = await ListAsync(world, world.Run);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        Items(answer).Length.ShouldBe(50);

        var last = Items(answer)[^1];
        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);
        await ShouldReadInIndexOrderAsync(scope, world, attemptNo: null, firstPage: true, default, Guid.Empty);
        await ShouldReadInIndexOrderAsync(
            scope,
            world,
            attemptNo: null,
            firstPage: false,
            last.GetProperty("created_at").GetDateTimeOffset(),
            last.GetProperty("artifact_id").GetGuid());
    }

    /// <summary>
    /// 20,000 files of one run over 50 attempts: a page of one attempt is keyed to that attempt in the index, so
    /// walking the run-wide order and discarding the other attempts' rows fails here.
    /// </summary>
    [Fact]
    public async Task List_OneAttemptOfMany_PageReadsThroughTheAttemptPageIndex()
    {
        await using var world = await StartAsync(BothViewers);
        await SeedManyAsync(world, world.Run, 20_000, attempts: 50);
        await _fixture.ExecuteAsync(
            world.Database, "analyze public.artifact; analyze public.project; analyze public.artifact_kind_policy");

        var answer = await ListAsync(world, world.Run, $"?execution_key={KeyA}&attempt_no=7");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        Items(answer).Length.ShouldBe(50);

        var last = Items(answer)[^1];
        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);
        await ShouldReadInIndexOrderAsync(scope, world, attemptNo: 7, firstPage: true, default, Guid.Empty);
        await ShouldReadInIndexOrderAsync(
            scope,
            world,
            attemptNo: 7,
            firstPage: false,
            last.GetProperty("created_at").GetDateTimeOffset(),
            last.GetProperty("artifact_id").GetGuid());
    }

    private static async Task ShouldReadInIndexOrderAsync(
        TenantScope scope, World world, int? attemptNo, bool firstPage, DateTimeOffset createdAt, Guid id)
    {
        var plan = await scope.ScalarAsync<string>(
            "explain (analyze, buffers, format json) " + RunArtifactListSql.For(attemptNo is not null, firstPage),
            ("run_id", world.Run),
            ("execution_key", KeyA),
            ("attempt_no", attemptNo ?? 1),
            ("can_read_sensitive", false),
            ("cursor_created_at", createdAt.ToUniversalTime()),
            ("cursor_id", id),
            ("limit", 51));
        TestContext.Current.TestOutputHelper?.WriteLine(plan);

        var index = attemptNo is null ? "artifact_run_page_idx" : "artifact_run_attempt_page_idx";
        var nodes = PlanJson.Nodes(plan);
        PlanJson.UsesIndex(nodes, index).ShouldBeTrue(plan);
        PlanJson.ScansSequentially(nodes, "artifact").ShouldBeFalse(plan);
        nodes.ShouldNotContain(node => node.GetProperty("Node Type").GetString() == "Sort", plan);

        if (attemptNo is not null)
        {
            var condition = nodes
                .Single(node => node.TryGetProperty("Index Name", out var name) && name.GetString() == index)
                .GetProperty("Index Cond").GetString().ShouldNotBeNull();
            condition.ShouldContain("execution_key", Case.Sensitive, plan);
            condition.ShouldContain("attempt_no", Case.Sensitive, plan);
        }
    }

    /// <summary>Ready trace rows of one run, seeded by one statement, several to a <c>created_at</c>.</summary>
    private Task SeedManyAsync(World world, Guid run, int count, int attempts = 1) => _fixture.ExecuteAsync(
        world.Database,
        $"""
        insert into public.artifact
          (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, media_type, checksum,
           sensitivity, scan_state, state, bytes, created_at)
        select f.id, '{world.Org:D}', '{world.Project:D}', '{run:D}', '{KeyA}', f.attempt, 'trace',
               'org/{world.Org:D}/project/{world.Project:D}/run/{run:D}/attempt/{KeyA}/' || f.attempt || '/' || f.id::text,
               'application/zip', 'sha256:' || repeat('c', 64), 'normal', 'clean', 'ready', 10,
               timestamptz '2027-01-01T00:00:00Z' + make_interval(secs => f.n / 3)
          from (select gen_random_uuid() as id, g as n, 1 + g % {attempts} as attempt
                  from generate_series(1, {count}) g) f
        """);
}
