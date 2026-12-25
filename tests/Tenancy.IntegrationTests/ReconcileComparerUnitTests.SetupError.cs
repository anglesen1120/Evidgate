using Evidgate.Modules.Orchestrator.Application.Runs;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ReconcileComparerUnitTests
{
    /// <summary>
    /// A closed shard whose first close stored <c>stopped_by = setup_error</c> names <c>setup_error</c> at its shard
    /// index, never the timeout code, even when its declared events match the stored ones exactly.
    /// </summary>
    [Fact]
    public void A_SetupError_Stop_Names_SetupError_Not_ShardTimeout()
    {
        var result = ReconcileComparer.CompareEvents(
            [Planned("producer-1", shardIndex: 3, declaredLastSequence: 1, declaredCount: 1, stoppedBy: "setup_error")],
            [Observed("producer-1", upTo: 1, min: 1, max: 1)]);

        var reason = result.Missing.ShouldHaveSingleItem();
        reason.Code.ShouldBe(ReconcileMissingCodes.SetupError);
        reason.ProducerId.ShouldBe("producer-1");
        reason.Detail.ShouldBe("shard_index=3");
    }

    /// <summary>Positive control: a <c>shard_timeout</c> stop keeps naming the timeout code.</summary>
    [Fact]
    public void A_ShardTimeout_Stop_Still_Names_ShardTimeout()
    {
        var result = ReconcileComparer.CompareEvents(
            [Planned("producer-1", shardIndex: 2, declaredLastSequence: 1, declaredCount: 1, stoppedBy: "shard_timeout")],
            [Observed("producer-1", upTo: 1, min: 1, max: 1)]);

        result.Missing.ShouldHaveSingleItem().Code.ShouldBe(ReconcileMissingCodes.ShardTimeout);
    }

    /// <summary>Any other non-null stop value keeps the timeout code.</summary>
    [Fact]
    public void Any_Other_Stop_Keeps_ShardTimeout()
    {
        var result = ReconcileComparer.CompareEvents(
            [Planned("producer-1", declaredLastSequence: 1, declaredCount: 1, stoppedBy: "stopped_elsewhere")],
            [Observed("producer-1", upTo: 1, min: 1, max: 1)]);

        result.Missing.ShouldHaveSingleItem().Code.ShouldBe(ReconcileMissingCodes.ShardTimeout);
    }

    /// <summary>
    /// A stop and one or more blocked finishes on the same closed shard are independent evidence, so the comparison
    /// names <c>setup_error</c> twice with distinct details, ordered by detail; the finisher collapses equal codes.
    /// </summary>
    [Fact]
    public void A_SetupError_Stop_Beside_A_Blocked_Finish_Adds_Two_SetupError_Entries()
    {
        var result = ReconcileComparer.CompareEvents(
            [Planned("producer-1", shardIndex: 4, declaredLastSequence: 1, declaredCount: 1, stoppedBy: "setup_error")],
            [Observed("producer-1", upTo: 1, min: 1, max: 1, blocked: 2)]);

        result.Missing.Select(reason => $"{reason.Code}|{reason.Detail}").ShouldBe(
            [
                $"{ReconcileMissingCodes.SetupError}|blocked=2",
                $"{ReconcileMissingCodes.SetupError}|shard_index=4",
            ]);
    }
}
