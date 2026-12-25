// Reports refused at completion and report tasks delivered twice: what the run says about them, and that a repeat
// adds no second reconcile trigger.
using Evidgate.Modules.Orchestrator.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class EvidenceRawReportEnqueueTests
{
    [Theory]
    [InlineData("application/xml", "media_type_mismatch", "incomplete|artifact_missing")]
    [InlineData("application/xml", "checksum_mismatch", "incomplete|artifact_missing")]
    [InlineData("application/xml", "upload_expired", "complete|")]
    [InlineData("text/html", "checksum_mismatch", "complete|")]
    [InlineData("text/html", "media_type_mismatch", "incomplete|artifact_missing")]
    public async Task UnreadReport_RefusedAtCompletion_LeavesTheGapUnlessThereWasNothingToRead(
        string mediaType, string code, string revision)
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, ProducerKind);
        var refused = await MintAndUploadAsync(world, runId, "raw_report", mediaType, MappableUploadBody);
        await RefuseAsync(world, refused, code);
        await StorePassedAttemptAsync(world, runId);
        await CloseCollectionAsync(world, runId);
        (await ReconcileAsync(world, runId)).ShouldBeTrue();

        (await RevisionsAsync(world, runId)).ShouldHaveSingleItem().ShouldBe("1|" + revision);
    }

    // The refused one was minted before the good one completed, and still is not replaced by it.
    [Fact]
    public async Task UnreadReport_RefusedAfterAnotherReportCompleted_IsNotReplacedByIt()
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, ProducerKind);
        var refused = await MintAndUploadAsync(world, runId, "raw_report", XmlType, MappableUploadBody);
        var good = await UploadReportAsync(world, runId, MappableUploadBody);
        await RefuseAsync(world, refused, "media_type_mismatch");
        await ParseAsync(world, good);
        await CloseCollectionAsync(world, runId);
        (await ReconcileAsync(world, runId)).ShouldBeTrue();

        (await RevisionsAsync(world, runId)).ShouldHaveSingleItem().ShouldContain("artifact_missing");
        (await UnreadAsync(world, runId)).ShouldHaveSingleItem().ReplacedBy.ShouldBeNull();
    }

    [Fact]
    public async Task UnreadReport_RefusedAfterTheRunWasDecided_WritesARevisionThatNamesIt()
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, ProducerKind);
        var late = await MintAndUploadAsync(world, runId, "raw_report", XmlType, PadToCap("{\"a\":1}"));
        await StorePassedAttemptAsync(world, runId);
        await CloseCollectionAsync(world, runId);
        (await ReconcileAsync(world, runId)).ShouldBeTrue();
        (await RevisionsAsync(world, runId)).ShouldHaveSingleItem().ShouldBe("1|complete|");

        (await CompleteAsync(world, late)).Text("state").ShouldBe("rejected");
        (await ReconcileAsync(world, runId)).ShouldBeTrue();

        var revisions = await RevisionsAsync(world, runId);
        revisions.Length.ShouldBe(2);
        revisions[0].ShouldBe("1|complete|");
        revisions[1].ShouldBe("2|incomplete|artifact_missing");
    }

    [Theory]
    [InlineData("application/xml", "junit")]
    [InlineData("application/xml", "nothing_mapped")]
    [InlineData("text/html", "html")]
    public async Task ReportTasks_DeliveredTwice_LeaveOneTriggerEach(string mediaType, string kind)
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, ProducerKind);
        var body = kind == "nothing_mapped" ? NothingMappedBody : MappableUploadBody;
        var artifactId = await MintAndUploadAsync(world, runId, "raw_report", mediaType, body);
        await CompleteSucceedsAsync(world, artifactId);
        await RunArtifactParseAsync(world, artifactId);
        await ParseAsync(world, artifactId);
        var triggers = await ReconcileTriggersAsync(world);
        triggers.ShouldBeGreaterThan(0);

        await RunArtifactParseAsync(world, artifactId);
        await ParseAsync(world, artifactId);

        (await ReconcileTriggersAsync(world)).ShouldBe(triggers);
    }

    [Fact]
    public async Task ReportCheck_RedeliveredAndNowRejecting_StillAsksForARevision()
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, ProducerKind);
        var artifactId = await UploadReportAsync(world, runId, MappableUploadBody);
        await RunArtifactParseAsync(world, artifactId);
        var triggers = await ReconcileTriggersAsync(world);

        await RejectArtifactAsync(world, artifactId);

        (await ReconcileTriggersAsync(world)).ShouldBe(triggers + 1);
    }

    private Task RefuseAsync(World world, Guid artifactId, string code) =>
        _fixture.ExecuteAsync(world.Database,
            $"update public.artifact set state = 'rejected', failure_code = '{code}' where id = '{artifactId:D}'");

    private Task<long> ReconcileTriggersAsync(World world) =>
        _fixture.ScalarAsync<long>(world.Database,
            "select count(*) from public.outbox where task_type = "
            + $"'{RunReconcileContract.OutboxTaskType}' and org_id = '{world.Org:D}'");
}
