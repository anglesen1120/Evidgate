using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>What a claim does with a job whose document it cannot use, the queue select's plan, and its cost.</summary>
public sealed partial class JobClaimTests
{
    [Theory]
    [InlineData("missing")]
    [InlineData("unreadable")]
    [InlineData("other-run")]
    public async Task Claim_BrokenDocumentAtTheHead_ReturnsTheJobBehindIt_AndSetsTheHeadUnschedulable(string mode)
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var broken = await SeedBrokenHeadAsync(world, pool, mode);
        var good = await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(60));

        JobId(await world.ClaimAsync(agent)).ShouldBe(good);

        var head = await world.JobAsync(broken);
        head.State.ShouldBe("unschedulable");
        head.Epoch.ShouldBe(0);
        (await world.LeasesAsync(broken)).ShouldBeEmpty();
        (await AuditAsync(world, "job.unschedulable", broken)).ShouldBe(1);
        (await AuditAsync(world, "job.claim", broken)).ShouldBe(0);
        (await AuditAsync(world, "job.claim", good)).ShouldBe(1);
    }

    [Fact]
    public async Task Claim_SelectOverTenThousandQueuedJobs_UsesTheClaimIndexWithoutASort()
    {
        await using var world = await StartAsync();
        var run = await world.SeedRunAsync();
        var pools = new List<Guid>();
        int[] sizes = [500, 10_000, 500];
        for (var p = 0; p < sizes.Length; p++)
        {
            var pool = await world.SeedPoolAsync();
            pools.Add(pool);
            await SeedQueuedAsync(world, pool, run, shardOffset: p * 10_000, count: sizes[p]);
        }

        await world.ExecuteAsync("analyze public.job; analyze public.run; analyze public.agent_pool;");

        await using var app = await TenantScope.BeginAsync(
            _fixture.AppConnectionString(world.Database), world.Org, world.Project);
        var plan = await app.ScalarAsync<string>(
            "explain (format json) " + JobLeaseSql.NextQueued,
            ("org_id", world.Org),
            ("pool_id", pools[1]));
        var (nodeTypes, indexNames) = ListRunsIndexPlanTests.PlanNodes(plan);

        indexNames.ShouldContain("job_claim_idx", plan);
        nodeTypes.ShouldNotContain("Sort", plan);
        nodeTypes.ShouldNotContain("Incremental Sort", plan);
    }

    [Fact]
    public async Task Claim_StatementCount_IsTheSameWithOneQueuedJobAndWithMany()
    {
        await using var world = await StartAsync();
        var warmPool = await world.SeedPoolAsync();
        var warmAgent = await world.SeedAgentAsync(warmPool);
        await world.SeedJobAsync(warmPool);
        JobId(await world.ClaimAsync(warmAgent));

        var onePool = await world.SeedPoolAsync();
        var oneAgent = await world.SeedAgentAsync(onePool);
        await world.SeedJobAsync(onePool);
        var manyPool = await world.SeedPoolAsync();
        var manyAgent = await world.SeedAgentAsync(manyPool);
        for (var i = 0; i < 15; i++)
        {
            await world.SeedJobAsync(manyPool, age: TimeSpan.FromSeconds(15 - i));
        }

        var one = await CountClaimStatementsAsync(world, oneAgent);
        var many = await CountClaimStatementsAsync(world, manyAgent);

        one.ShouldBeGreaterThan(0);
        many.ShouldBe(one);
        _output.WriteLine($"claim statements: one queued job {one}, fifteen queued jobs {many}");
    }

    private async Task<Guid> SeedBrokenHeadAsync(JobLeaseWorld world, Guid pool, string mode)
    {
        var age = TimeSpan.FromSeconds(300);
        switch (mode)
        {
            case "missing":
                return await world.SeedJobAsync(pool, age: age, specHash: JobSpecSamples.FreshHash());
            case "other-run":
                {
                    var jobRun = await world.SeedRunAsync();
                    var otherRun = await world.SeedRunAsync();
                    var written = await world.Specs.WriteAsync(
                        otherRun,
                        JobSpecSamples.Valid(otherRun, world.Specs.SuiteRevision, world.Specs.EnvironmentRevision));
                    written.IsSuccess.ShouldBeTrue(written.Error?.Message);

                    return await world.SeedJobAsync(pool, runId: jobRun, age: age, specHash: written.Value);
                }

            default:
                {
                    var job = await world.SeedJobAsync(pool, age: age);
                    var hash = await _fixture.ScalarAsync<string>(
                        world.Database, $"select job_spec_hash from public.job where id = '{job:D}'");
                    await world.Specs.MutateOwnerAsync(
                        "update public.job_spec set spec = jsonb_set(spec, '{repo}', to_jsonb(@value::text), true) "
                        + "where job_spec_hash = @hash",
                        ("value", JobSpecSamples.OtherRepo),
                        ("hash", hash));

                    return job;
                }
        }
    }

    private static Task SeedQueuedAsync(JobLeaseWorld world, Guid pool, Guid run, int shardOffset, int count) =>
        world.ExecuteAsync(
            $"""
             insert into public.job
                 (id, org_id, run_id, shard_id, pool_id, capability_requirement, job_spec_hash, side_effecting,
                  run_namespace, created_at)
             select gen_random_uuid(), '{world.Org:D}', '{run:D}', 'shard-' || ({shardOffset} + g), '{pool:D}',
                    jsonb_build_object(), 'sha256:' || repeat('a', 64), false, 'ns-explain',
                    now() - make_interval(secs => g)
               from generate_series(1, {count}) g
             """);

    private static async Task<int> CountClaimStatementsAsync(JobLeaseWorld world, LeaseAgent agent)
    {
        world.Host.Statements.Clear();
        JobId(await world.ClaimAsync(agent));

        return world.Host.Statements.Snapshot()
            .Count(sql => !sql.Contains("platform_setting", StringComparison.Ordinal));
    }
}
