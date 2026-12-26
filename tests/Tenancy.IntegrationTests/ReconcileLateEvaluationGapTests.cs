using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ReconcileRunTests
{
    [Fact]
    public async Task LateEval_AcceptedInsideTheWindow_ReconciledAfterItCloses_StillAddsRevisionAndEvaluation()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        await StartEvaluatedIncompleteRunAsync(world);
        var first = await LiveEvaluationSnapshotAsync(world, revision: 1);
        (await LateWindowOpenAsync(world, world.RunId)).ShouldBeTrue();
        await PostSecondSequenceAsync(world);

        // Ingest decides lateness; the queued attempt runs when the window is already spent.
        await CloseLateWindowAsync(world, world.RunId);
        (await LateWindowOpenAsync(world, world.RunId)).ShouldBeFalse();
        await DispatchAndReconcileAsync(world, expectedReconciles: 1);
        await DispatchFrozenEvaluationsAsync(world, expectedDone: 2);

        (await RevisionCountAsync(world)).ShouldBe(2);
        (await EvaluationRowsAsync(world)).ShouldBe(2);
        (await LiveRowsAsync(world, revision: 2)).ShouldBe(1);
        (await LiveEvaluationSnapshotAsync(world, revision: 1)).ShouldBe(first);
    }

    [Fact]
    public async Task LateEval_CanceledRunWithFrozenEvidence_NoNewRevisionAndNoEvaluation()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: owned.Name);
        await SeedPinnedPolicyAsync(world, world.RunId, "trace");
        // Only a reprocess freezes evidence for a canceled run; a settled run cannot be canceled afterwards.
        var arranged = await ArrangeCanceledReprocessAsync(world);
        await DropFreezeTriggersAsync(world);
        await OpenLateWindowAsync(world, world.RunId);

        await PostSecondSequenceAsync(world);
        await DrainLateEvaluationQueueAsync(world);

        (await EventFlagAsync(world, sequence: 2, column: "after_cancel")).ShouldBeTrue();
        (await EventFlagAsync(world, sequence: 2, column: "late")).ShouldBeFalse();
        (await RevisionCountAsync(world)).ShouldBe(1);
        (await RevisionRowAsync(world, world.RunId, 1)).ShouldBe(arranged.RevisionOne);
        (await EvaluationRowsAsync(world)).ShouldBe(0);
        (await ReconcileTaskCountAsync(world)).ShouldBe(0);
        (await FrozenEvaluationTaskCountAsync(world)).ShouldBe(0);
        (await StateAsync(world, world.RunId)).ShouldBe("canceled");
    }

    /// <summary>The event that completes the first shard's declaration, for the plan's unanswered execution.</summary>
    private static async Task PostSecondSequenceAsync(IngestTestWorld world)
    {
        var accepted = await IngestQaRequests.PostEventsAsync(world.Client, world.RunId,
            IngestQaRequests.Batch(IngestQaRequests.Event(Guid.CreateVersion7(),
                world.Plan.Executions[^1].ExecutionKey, sequence: 2)));
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
        accepted.Body.GetProperty("accepted").GetInt32().ShouldBe(1);
    }
}
