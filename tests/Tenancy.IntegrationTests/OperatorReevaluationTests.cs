using System.Net;
using Evidgate.Modules.Orchestrator.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

// The operator's re-evaluation ask against a real PostgreSQL. The freeze's own evaluation trigger is dropped wherever
// a case must show that the ask, and not the freeze, produced the evaluation.
public sealed partial class ReconcileRunTests
{
    [Fact]
    public async Task Post_FrozenRun_QueuesOneTaskThatEvaluatesTheRunOnce()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        await StartFrozenUnevaluatedRunAsync(world);
        await using var host = await OperatorReevaluationHost.StartAsync(_fixture, owned.Name);
        var announced = await world.CountAsync("outbox", "true");

        var answer = await host.AskAsync(world.Org, world.RunId);

        answer.Status.ShouldBe(HttpStatusCode.Accepted, answer.ErrorMessage);
        (await world.CountAsync("outbox", "true")).ShouldBe(announced, "other subscribers of a freeze do not run again");
        answer.Body.GetProperty("evidence_revision").GetInt32().ShouldBe(1);
        (await FrozenEvaluationTaskCountAsync(world)).ShouldBe(1);
        (await EvaluationRowsAsync(world)).ShouldBe(0, "the ask queues; the handler decides");

        await DispatchFrozenEvaluationsAsync(world, expectedDone: 1);

        (await world.ScalarAsync<string>($"select state from public.task where id = '{answer.Id("task_id"):D}'"))
            .ShouldBe("done");
        (await EvaluationRowsAsync(world)).ShouldBe(1);
        (await LiveRowsAsync(world, revision: 1)).ShouldBe(1);
    }

    [Fact]
    public async Task Post_AskedTwiceWithUnchangedInputs_KeepsOneLiveRow()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        await StartFrozenUnevaluatedRunAsync(world);
        await using var host = await OperatorReevaluationHost.StartAsync(_fixture, owned.Name);

        var first = await host.AskAsync(world.Org, world.RunId);
        await DispatchFrozenEvaluationsAsync(world, expectedDone: 1);
        var decided = await LiveEvaluationSnapshotAsync(world, revision: 1);
        var second = await host.AskAsync(world.Org, world.RunId);
        await DispatchFrozenEvaluationsAsync(world, expectedDone: 2);

        second.Status.ShouldBe(HttpStatusCode.Accepted, second.ErrorMessage);
        second.Id("task_id").ShouldNotBe(first.Id("task_id"), "each ask is work of its own");
        (await LiveRowsAsync(world, revision: 1)).ShouldBe(1);
        (await EvaluationRowsAsync(world)).ShouldBe(1);
        (await LiveEvaluationSnapshotAsync(world, revision: 1)).ShouldBe(decided);
    }

    [Fact]
    public async Task Post_AfterLateEvidence_AddsARowForTheNewRevision_AndLeavesTheOldRowUnchanged()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        await StartFrozenUnevaluatedRunAsync(world);
        await using var host = await OperatorReevaluationHost.StartAsync(_fixture, owned.Name);
        await host.AskAsync(world.Org, world.RunId);
        await DispatchFrozenEvaluationsAsync(world, expectedDone: 1);
        var first = await LiveEvaluationSnapshotAsync(world, revision: 1);
        await FreezeLateRevisionAsync(world);

        var answer = await host.AskAsync(world.Org, world.RunId);
        await DispatchFrozenEvaluationsAsync(world, expectedDone: 2);

        answer.Status.ShouldBe(HttpStatusCode.Accepted, answer.ErrorMessage);
        answer.Body.GetProperty("evidence_revision").GetInt32().ShouldBe(2, "no number means the newest revision");
        (await LiveRowsAsync(world, revision: 2)).ShouldBe(1);
        (await EvaluationRowsAsync(world)).ShouldBe(2);
        (await LiveEvaluationSnapshotAsync(world, revision: 1)).ShouldBe(first);
    }

    [Fact]
    public async Task Post_NamedOlderRevision_EvaluatesThatRevisionOnly()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        await StartFrozenUnevaluatedRunAsync(world);
        await FreezeLateRevisionAsync(world);
        await using var host = await OperatorReevaluationHost.StartAsync(_fixture, owned.Name);

        var answer = await host.AskAsync(world.Org, world.RunId, "{\"evidence_revision\":1}");
        await DispatchFrozenEvaluationsAsync(world, expectedDone: 1);

        answer.Status.ShouldBe(HttpStatusCode.Accepted, answer.ErrorMessage);
        answer.Body.GetProperty("evidence_revision").GetInt32().ShouldBe(1);
        (await LiveRowsAsync(world, revision: 1)).ShouldBe(1);
        (await EvaluationRowsAsync(world)).ShouldBe(1, "the newer revision was not asked for");
    }

    [Fact]
    public async Task Post_DecisionUsedByARelease_IsNotChangedByAskingAgain()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        var policy = await SeedPinnedPolicyAsync(world, world.RunId, "trace");
        await StartIncompleteRunAsync(world);
        await DispatchFrozenEvaluationsAsync(world, expectedDone: 1);
        var used = await LiveEvaluationSnapshotAsync(world, revision: 1);
        var release = await SeedReleaseDecisionAsync(world, policy);
        await using var host = await OperatorReevaluationHost.StartAsync(_fixture, owned.Name);

        var answer = await host.AskAsync(world.Org, world.RunId);
        await DispatchFrozenEvaluationsAsync(world, expectedDone: 2);

        answer.Status.ShouldBe(HttpStatusCode.Accepted, answer.ErrorMessage);
        (await LiveEvaluationSnapshotAsync(world, revision: 1)).ShouldBe(used);
        (await EvaluationRowsAsync(world)).ShouldBe(1);
        (await ReleaseDecisionsAsync(world)).ShouldBe(release);
    }

    [Fact]
    public async Task Post_Accepted_WritesOneAuditRowInTheOrgsTrail()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        await StartFrozenUnevaluatedRunAsync(world);
        await using var host = await OperatorReevaluationHost.StartAsync(_fixture, owned.Name);

        var answer = await host.AskAsync(world.Org, world.RunId);

        answer.Status.ShouldBe(HttpStatusCode.Accepted, answer.ErrorMessage);
        (await world.CountAsync("audit_log", "action = 'run.reevaluate'")).ShouldBe(1);
        (await world.ScalarAsync<string>(
            "select concat_ws('|', org_id, actor_type, actor_id, object_type, object_id, project_id, metadata) "
            + "from public.audit_log where action = 'run.reevaluate'"))
            .ShouldBe(
                $"{world.Org:D}|platform_operator|{host.OperatorId:D}|run|{world.RunId:D}|{world.Project:D}|"
                + "{\"evidence_revision\": \"1\"}");
    }

    /// <summary>Revision one frozen for an incomplete run, with no evaluation and nothing on its way to one.</summary>
    private async Task StartFrozenUnevaluatedRunAsync(IngestTestWorld world)
    {
        await SeedPinnedPolicyAsync(world, world.RunId, "trace");
        await StartIncompleteRunAsync(world);
        await DropFreezeTriggersAsync(world);
    }

    /// <summary>Late evidence freezes revision two, again without its evaluation trigger.</summary>
    private async Task FreezeLateRevisionAsync(IngestTestWorld world)
    {
        await OpenLateWindowAsync(world, world.RunId);
        await PostSecondSequenceAsync(world);
        await DispatchAndReconcileAsync(world, expectedReconciles: 1);
        await DropFreezeTriggersAsync(world);
        (await RevisionCountAsync(world)).ShouldBe(2);
    }

    private static Task DropFreezeTriggersAsync(IngestTestWorld world) =>
        world.Fixture.ExecuteAsync(
            world.Database,
            $"delete from public.outbox where task_type = '{EvidenceRevisionFrozenContract.OutboxTaskType}' "
            + "and dispatched_at is null");

    private static Task<long> LiveRowsAsync(IngestTestWorld world, int revision) =>
        world.CountAsync(
            "evaluation",
            $"mode = 'live' and org_id = '{world.Org:D}' and run_id = '{world.RunId:D}' "
            + $"and evidence_revision = {revision}");

    /// <summary>A release of the run's project whose stored decision names the run's evaluation.</summary>
    private static async Task<string> SeedReleaseDecisionAsync(IngestTestWorld world, Guid policy)
    {
        var release = Guid.CreateVersion7();
        await world.Fixture.ExecuteAsync(
            world.Database,
            "insert into public.release (id, org_id, project_id, name, state, created_by) "
            + $"values ('{release:D}', '{world.Org:D}', '{world.Project:D}', 'uses-evaluation', 'active', 'test'); "
            + "insert into public.release_decision (id, org_id, release_id, policy_revision_id, "
            + "component_evaluations, completeness, decision, inputs_hash) "
            + $"select '{Guid.CreateVersion7():D}', org_id, '{release:D}', '{policy:D}', "
            + "jsonb_build_array(jsonb_build_object('evaluation_id', id)), 'incomplete', 'INCONCLUSIVE', "
            + $"'sha256:{new string('c', 64)}' from public.evaluation "
            + $"where org_id = '{world.Org:D}' and run_id = '{world.RunId:D}' and mode = 'live'");

        return await ReleaseDecisionsAsync(world);
    }

    private static Task<string> ReleaseDecisionsAsync(IngestTestWorld world) =>
        world.ScalarAsync<string>(
            "select jsonb_agg(to_jsonb(d) order by d.created_at, d.id)::text from public.release_decision d "
            + $"where d.org_id = '{world.Org:D}'");
}
