using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The published daily ceiling governs every reservation after it is lowered: the held room is cap minus the day's
/// existing spend, a refusal leaves that spend untouched, and the threshold alert is claimed at most once.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiCallAdmissionSpendTests(PostgresTenancyFixture fixture)
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    [Fact]
    public async Task LoweredCapBelowTodaysSpend_NextReservationIsRefusedAndSpendStays()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(AiCallAdmissionTestSupport.Metered()));
        var sink = new RecordingAlertSink();
        await using var world = await AiSpendTestWorld.StartAsync(
            _fixture, adapter: provider, capMicro: 10_000, alerts: sink);
        var tenant = world.Primary;
        var today = await world.TodayAsync();
        for (var i = 0; i < 3; i++)
        {
            (await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();
        }

        await using var publisher = await AiSettingsPublisher.CreateAsync(world, new TestPlatformSecretProtector());
        await publisher.PublishCapAsync(2_500);
        (await world.SpendMicroAsync(today)).ShouldBe(1_500);
        sink.SpendCalls.ShouldBe(0);

        var refused = await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken);

        AiSpendTestWorld.ReasonOf(refused).ShouldBe(HealingLlmRefusals.AiSpendCapReached);
        provider.Calls.ShouldBe(3);
        (await world.SpendMicroAsync(today)).ShouldBe(1_500);
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.CallsAsync(tenant.Org)).Count.ShouldBe(3);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro - 1_500, 0L));
        (await world.AlertedAsync(today)).ShouldBeFalse();
        sink.SpendCalls.ShouldBe(0);
    }

    [Fact]
    public async Task LoweredCapWithExactRemainingRoom_ConcurrentCalls_OneSucceedsAndAlertFiresOnce()
    {
        var sink = new RecordingAlertSink();
        var provider = new RecordingGateProvider { BlockAtCall = 4 };
        await using var world = await AiSpendTestWorld.StartAsync(
            _fixture, adapter: provider, capMicro: 10_000, alerts: sink);
        var tenant = world.Primary;
        var today = await world.TodayAsync();
        for (var i = 0; i < 3; i++)
        {
            (await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();
        }

        await using var publisher = await AiSettingsPublisher.CreateAsync(world, new TestPlatformSecretProtector());
        await publisher.PublishCapAsync(3_500);
        (await world.SpendMicroAsync(today)).ShouldBe(1_500);

        var calls = Enumerable.Range(0, 4)
            .Select(_ => world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken)).ToList();
        (await AiSpendTestWorld.WaitUntilAsync(
            () => provider.Entered && calls.Count(call => call.IsCompleted) == 3,
            TimeSpan.FromSeconds(20))).ShouldBeTrue();
        provider.Release();
        var results = await Task.WhenAll(calls);

        provider.Calls.ShouldBe(4);
        results.Count(result => result.IsSuccess).ShouldBe(1);
        var refused = results.Where(result => !result.IsSuccess).ToList();
        refused.Count.ShouldBe(3);
        foreach (var result in refused)
        {
            AiSpendTestWorld.ReasonOf(result).ShouldBe(HealingLlmRefusals.AiSpendCapReached);
        }

        results.Single(result => result.IsSuccess).Value!.Result.Status.ShouldBe(HealingLlmStatuses.Ok);
        sink.SpendCalls.ShouldBe(1);
        var alert = sink.Alerts.ShouldHaveSingleItem();
        alert.Day.ShouldBe(today);
        alert.CapMicro.ShouldBe(3_500);
        alert.SpentMicro.ShouldBe(3_500);
        alert.ThresholdPercent.ShouldBe(80);
        (await world.AlertedAsync(today)).ShouldBeTrue();
        (await world.SpendMicroAsync(today)).ShouldBe(2_000);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro - 2_000, 0L));
        (await world.OpenReserveCountAsync()).ShouldBe(0);
    }
}
