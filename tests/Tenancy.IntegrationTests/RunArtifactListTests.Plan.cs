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
        await ShouldReadInIndexOrderAsync(scope, world, firstPage: true, default, Guid.Empty);
        await ShouldReadInIndexOrderAsync(
            scope,
            world,
            firstPage: false,
            last.GetProperty("created_at").GetDateTimeOffset(),
            last.GetProperty("artifact_id").GetGuid());
    }

    private static async Task ShouldReadInIndexOrderAsync(
        TenantScope scope, World world, bool firstPage, DateTimeOffset createdAt, Guid id)
    {
        var plan = await scope.ScalarAsync<string>(
            "explain (analyze, buffers, format json) " + RunArtifactListSql.For(ofAttempt: false, firstPage),
            ("run_id", world.Run),
            ("can_read_sensitive", false),
            ("cursor_created_at", createdAt.ToUniversalTime()),
            ("cursor_id", id),
            ("limit", 51));
        TestContext.Current.TestOutputHelper?.WriteLine(plan);

        var (nodeTypes, indexNames, sequentialScans) = AuthoringTimelineTests.PlanNodes(plan);
        indexNames.ShouldContain("artifact_run_page_idx", plan);
        sequentialScans.ShouldNotContain("artifact", plan);
        nodeTypes.ShouldNotContain("Sort", plan);
    }

    /// <summary>Ready trace rows of one run, seeded by one statement, several to a <c>created_at</c>.</summary>
    private Task SeedManyAsync(World world, Guid run, int count) => _fixture.ExecuteAsync(
        world.Database,
        $"""
        insert into public.artifact
          (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, media_type, checksum,
           sensitivity, scan_state, state, bytes, created_at)
        select f.id, '{world.Org:D}', '{world.Project:D}', '{run:D}', '{KeyA}', 1, 'trace',
               'org/{world.Org:D}/project/{world.Project:D}/run/{run:D}/attempt/{KeyA}/1/' || f.id::text,
               'application/zip', 'sha256:' || repeat('c', 64), 'normal', 'clean', 'ready', 10,
               timestamptz '2027-01-01T00:00:00Z' + make_interval(secs => f.n / 3)
          from (select gen_random_uuid() as id, g as n from generate_series(1, {count}) g) f
        """);
}
