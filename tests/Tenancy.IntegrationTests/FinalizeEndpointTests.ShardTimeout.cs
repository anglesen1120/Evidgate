using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class FinalizeEndpointTests
{
    private static Task<string?> SlotStoppedByAsync(IngestTestWorld world, string producerId = Producer) =>
        world.ScalarAsync<string?>(
            $"select stopped_by from public.producer_slot where run_id = '{world.RunId:D}' and producer_id = '{producerId}'");

    [Fact]
    public async Task Finalize_StoppedBy_FirstCloseStores_RepeatWithoutItKeepsIt()
    {
        await using var world = await IngestTestWorld.StartAsync(
            _fixture, IngestTestWorld.Writer(), boundOwnerId: IngestTestWorld.OwnerId, hosts: _hosts);
        await world.SetRunStateAsync("running");
        var body = await BodyAsync(world);
        body["stopped_by"] = "shard_timeout";

        var first = await FinalizeAsync(world.Client, world.RunId, body);

        first.Status.ShouldBe(HttpStatusCode.Accepted, first.ErrorMessage);
        (await SlotStoppedByAsync(world)).ShouldBe("shard_timeout");
        var slotVersion = await SlotVersionAsync(world);
        var runVersion = await RunVersionAsync(world);

        var repeat = await FinalizeAsync(world.Client, world.RunId, await BodyAsync(world));

        repeat.Status.ShouldBe(HttpStatusCode.Accepted, repeat.ErrorMessage);
        (await SlotStoppedByAsync(world)).ShouldBe("shard_timeout");
        (await SlotVersionAsync(world)).ShouldBe(slotVersion);
        (await RunVersionAsync(world)).ShouldBe(runVersion);
        (await ReconcileRowsAsync(world)).ShouldBe(1);
    }

    [Fact]
    public async Task Finalize_StoppedBy_AfterNormalClose_DoesNotStore()
    {
        await using var world = await IngestTestWorld.StartAsync(
            _fixture, IngestTestWorld.Writer(), boundOwnerId: IngestTestWorld.OwnerId, hosts: _hosts);
        await world.SetRunStateAsync("running");

        (await FinalizeAsync(world.Client, world.RunId, await BodyAsync(world))).Status.ShouldBe(HttpStatusCode.Accepted);
        var slotVersion = await SlotVersionAsync(world);
        var body = await BodyAsync(world);
        body["stopped_by"] = "shard_timeout";

        var repeat = await FinalizeAsync(world.Client, world.RunId, body);

        repeat.Status.ShouldBe(HttpStatusCode.Accepted, repeat.ErrorMessage);
        (await SlotStoppedByAsync(world)).ShouldBeNull();
        (await SlotVersionAsync(world)).ShouldBe(slotVersion);
    }

    [Theory]
    [InlineData("manual")]
    [InlineData(null)]
    [InlineData(1)]
    public async Task Finalize_StoppedBy_UnknownValueOrNull_422(object? stoppedBy)
    {
        await using var world = await IngestTestWorld.StartAsync(
            _fixture, IngestTestWorld.Writer(), boundOwnerId: IngestTestWorld.OwnerId, hosts: _hosts);
        await world.SetRunStateAsync("running");
        var runVersion = await RunVersionAsync(world);
        var body = await BodyAsync(world);
        body["stopped_by"] = stoppedBy;

        var answer = await FinalizeAsync(world.Client, world.RunId, body);

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        answer.ErrorCode.ShouldBe("request_invalid");
        Details(answer).ShouldHaveSingleItem().GetProperty("path").GetString().ShouldBe("/stopped_by");
        (await SlotClosedAsync(world)).ShouldBeFalse();
        (await SlotStoppedByAsync(world)).ShouldBeNull();
        (await RunStateAsync(world)).ShouldBe("running");
        (await RunVersionAsync(world)).ShouldBe(runVersion);
        (await OutboxRowsAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task Finalize_StoppedBy_WrongIdentity_403ProducerSlotTaken()
    {
        await using var world = await IngestTestWorld.StartAsync(
            _fixture, IngestTestWorld.Writer(), boundOwnerId: IngestTestWorld.OwnerId, hosts: _hosts);
        await world.SetRunStateAsync("running");
        var body = await BodyAsync(world);
        body["stopped_by"] = "shard_timeout";

        await using var foreign = HostFor(world, IngestTestWorld.Writer(IngestTestWorld.OtherOwnerId, world.Project));
        using var foreignClient = foreign.CreateClient();
        var answer = await FinalizeAsync(foreignClient, world.RunId, body);

        answer.Status.ShouldBe(HttpStatusCode.Forbidden);
        answer.ErrorCode.ShouldBe("producer_slot_taken");
        (await SlotClosedAsync(world)).ShouldBeFalse();
        (await SlotStoppedByAsync(world)).ShouldBeNull();
    }
}
