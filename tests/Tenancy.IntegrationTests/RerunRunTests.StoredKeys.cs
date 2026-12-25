using System.Net;
using Evidgate.Modules.Orchestrator.Domain;
using Shouldly;
using Xunit;
using World = Tenancy.IntegrationTests.RunCreationTests.World;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Runs planned before execution keys were computed over <c>annotation_id</c> hold keys over <c>test_case.id</c>.
/// Those runs keep working: reports match the stored keys, and a full rerun copies the stored plan instead of deriving
/// a new one.
/// </summary>
public sealed partial class RerunRunTests
{
    /// <summary>Rewrites the run's stored keys to the old formula, as the run would have been planned with them.</summary>
    private async Task StoreOldKeysAsync(World world, Guid runId)
    {
        foreach (var row in await RunCreationTests.PlannedKeysAsync(_fixture, world.Database, world.Org, runId))
        {
            var old = ExecutionKey.Compute(row.CaseId, row.VariantHash, row.TargetEnv);
            old.ShouldNotBe(row.Key, "the planner must have used the other id, or the rewrite proves nothing");
            await ExecuteAsync(
                world,
                """
                set session_replication_role = replica;
                update public.planned_execution set execution_key = @old
                 where org_id = @org and run_id = @run and execution_key = @key;
                set session_replication_role = origin;
                """,
                ("old", old),
                ("org", world.Org),
                ("run", runId),
                ("key", row.Key));
        }
    }

    private Task<List<string>> PlanOfAsync(World world, Guid runId) =>
        ColumnAsync(
            world,
            """
            select execution_key || '|' || case_revision_id::text || '|' || variant_hash || '|' || target_env || '|'
                   || shard_id || '|' || required::text
              from public.planned_execution
             where org_id = @org and run_id = @run
             order by execution_key
            """,
            ("org", world.Org),
            ("run", runId));

    private Task<List<string>> SlotsOfAsync(World world, Guid runId) =>
        ColumnAsync(
            world,
            "select producer_id from public.producer_slot where org_id = @org and run_id = @run order by shard_index",
            ("org", world.Org),
            ("run", runId));

    private static async Task<Guid> RerunOkAsync(World world, Guid parent, string scope)
    {
        var answer = await RerunAsync(world, parent, $$"""{"rerun_scope":"{{scope}}"}""");
        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        return answer.Id("run_id");
    }

    /// <summary>Fails the run's first planned execution and freezes the evidence a failed-subset rerun selects from.</summary>
    private async Task FailOneExecutionAsync(World world, Guid runId)
    {
        await ExecuteAsync(
            world,
            """
            insert into public.case_attempt
              (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            select gen_random_uuid(), pe.org_id, pe.run_id, pe.execution_key, tr.case_id, 1, 'failed', 'failed'
              from public.planned_execution pe
              join public.test_revision tr on tr.org_id = pe.org_id and tr.id = pe.case_revision_id
             where pe.org_id = @org and pe.run_id = @run
             order by pe.execution_key
             limit 1
            """,
            ("org", world.Org),
            ("run", runId));
        await PointAtRevisionAsync(world, runId, await AddRevisionAsync(world, runId));
    }

    [Fact]
    public async Task ParentWithOldKeys_AcceptsItsKeys_AndAFullRerunCopiesItsPlan()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var parent = await CreateParentAsync(world);
        await StoreOldKeysAsync(world, parent);

        // Every execution in one shard and one of them optional: a derivation from the manifest would answer neither.
        await ExecuteAsync(
            world,
            """
            set session_replication_role = replica;
            update public.planned_execution set shard_id = 'shard-1' where org_id = @org and run_id = @run;
            update public.planned_execution set required = false
             where id = (select id from public.planned_execution
                          where org_id = @org and run_id = @run order by execution_key limit 1);
            set session_replication_role = origin;
            """,
            ("org", world.Org),
            ("run", parent));
        var stored = await RunCreationTests.PlannedKeysAsync(_fixture, world.Database, world.Org, parent);

        var answers = await RunCreationTests.ReportAsync(
            _fixture, world.Database, world.Org, world.Project, parent, stored.Select(row => (row.Key, row.ShardId)));

        answers.ShouldAllBe(answer => answer.Status == HttpStatusCode.OK);
        answers.Sum(answer => answer.Body.GetProperty("accepted").GetInt32()).ShouldBe(stored.Count);

        var child = await RerunOkAsync(world, parent, "full");

        var plan = await PlanOfAsync(world, parent);
        plan.Count.ShouldBe(4);
        (await PlanOfAsync(world, child)).ShouldBe(plan);
        (await SlotsOfAsync(world, child)).ShouldBe(["shard-1", "shard-2"], "the manifest declares two shards");
    }

    [Fact]
    public async Task FullRerunOfAFailedSubsetOfASubset_CopiesTheWholeOldKeyPlanOfTheRoot()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var root = await CreateParentAsync(world);
        await StoreOldKeysAsync(world, root);
        await FailOneExecutionAsync(world, root);
        var subset = await RerunOkAsync(world, root, "failed_subset");
        await FailOneExecutionAsync(world, subset);
        var subsetOfSubset = await RerunOkAsync(world, subset, "failed_subset");
        (await PlanOfAsync(world, subsetOfSubset)).Count.ShouldBe(1);

        var whole = await RerunOkAsync(world, subsetOfSubset, "full");

        var plan = await PlanOfAsync(world, root);
        plan.Count.ShouldBe(4);
        (await PlanOfAsync(world, whole)).ShouldBe(plan);
        (await SlotsOfAsync(world, whole)).ShouldBe(["shard-1", "shard-2"]);
    }
}
