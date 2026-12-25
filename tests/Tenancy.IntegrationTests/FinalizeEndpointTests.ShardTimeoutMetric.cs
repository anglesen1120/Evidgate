using System.Diagnostics.Metrics;
using System.Net;
using Evidgate.BuildingBlocks.Observability;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class FinalizeEndpointTests
{
    [Fact]
    public async Task Finalize_StoppedBy_CountsShardTimeoutOnce_NotOnRepeat()
    {
        using var listener = new MeterListener();
        var measured = 0;
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == EvidgateTelemetry.MeterName
                && instrument.Name == EvidgateTelemetry.ShardTimeoutMetricName)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => Interlocked.Increment(ref measured));
        listener.Start();

        await using var world = await IngestTestWorld.StartAsync(
            _fixture, IngestTestWorld.Writer(), boundOwnerId: IngestTestWorld.OwnerId, hosts: _hosts);
        await world.SetRunStateAsync("running");
        var body = await BodyAsync(world);
        body["stopped_by"] = "shard_timeout";

        var first = await FinalizeAsync(world.Client, world.RunId, body);
        var repeat = await FinalizeAsync(world.Client, world.RunId, body);
        var plainRepeat = await FinalizeAsync(world.Client, world.RunId, await BodyAsync(world));

        first.Status.ShouldBe(HttpStatusCode.Accepted, first.ErrorMessage);
        repeat.Status.ShouldBe(HttpStatusCode.Accepted, repeat.ErrorMessage);
        plainRepeat.Status.ShouldBe(HttpStatusCode.Accepted, plainRepeat.ErrorMessage);
        measured.ShouldBe(1);
    }
}
