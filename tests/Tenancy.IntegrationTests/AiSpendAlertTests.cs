using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The 80 % platform-spend alert: one delivery per UTC day for the reserve that crosses the threshold, carrying only
/// the day's numbers, and a failing sink neither fails the call nor triggers another delivery.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiSpendAlertTests(PostgresTenancyFixture fixture)
{
    private static readonly string[] AlertPropertyNames =
        { "CapMicro", "Day", "SpentMicro", "ThresholdPercent" };

    private readonly PostgresTenancyFixture _fixture = fixture;

    /// <summary>
    /// Five concurrent holds fill a ten-thousand ceiling; the fourth crosses eighty percent and the fifth does not
    /// claim again, so exactly one alert is delivered with the day, spent, cap and threshold and no tenant identity.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_ConcurrentCallsCrossingEightyPercent_DeliverOneAlertWithDaySpentCapAndPercent()
    {
        var sink = new RecordingAlertSink();
        var gate = new GateProvider();
        await using var world = await AiSpendTestWorld.StartAsync(
            _fixture, adapter: gate, capMicro: 10_000, alerts: sink);
        var tenants = new List<AiSpendTestWorld.Tenant> { world.Primary };
        for (var i = 0; i < 4; i++)
        {
            tenants.Add(await world.AddTenantAsync());
        }

        var calls = tenants
            .Select(tenant => world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken))
            .ToList();
        var entered = await AiSpendTestWorld.WaitUntilAsync(() => gate.Entered == 5, TimeSpan.FromSeconds(20));
        entered.ShouldBeTrue("five holds should fit the ceiling and reach the provider");
        gate.Release();
        var results = await Task.WhenAll(calls);

        results.All(result => result.IsSuccess).ShouldBeTrue();
        results.All(result => result.Value!.Result.Status == HealingLlmStatuses.Ok).ShouldBeTrue();
        sink.SpendCalls.ShouldBe(1);
        var alert = sink.Alerts.ShouldHaveSingleItem();
        alert.Day.ShouldBe(await world.TodayAsync());
        alert.SpentMicro.ShouldBe(8_000);
        alert.CapMicro.ShouldBe(10_000);
        alert.ThresholdPercent.ShouldBe(80);
        typeof(SpendThresholdAlert).GetProperties().Select(property => property.Name).OrderBy(name => name)
            .ShouldBe(AlertPropertyNames);
        foreach (var tenant in tenants)
        {
            alert.ToString().ShouldNotContain(tenant.Org.ToString("D"));
        }

        (await world.AlertedAsync(alert.Day)).ShouldBeTrue();
        (await world.OpenReserveCountAsync()).ShouldBe(0);
    }

    /// <summary>
    /// A sink that throws while the threshold is crossed does not fail the call, and the next reserve above the
    /// threshold does not deliver the alert again: the day's claim is already committed.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_AlertSinkThrows_CallSucceedsAndNoSecondAlertIsDelivered()
    {
        var sink = new RecordingAlertSink { ThrowOnSpend = true };
        var gate = new GateProvider();
        await using var world = await AiSpendTestWorld.StartAsync(
            _fixture, adapter: gate, capMicro: 10_000, alerts: sink);
        var tenants = new List<AiSpendTestWorld.Tenant> { world.Primary };
        for (var i = 0; i < 4; i++)
        {
            tenants.Add(await world.AddTenantAsync());
        }

        var calls = tenants
            .Select(tenant => world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken))
            .ToList();
        var entered = await AiSpendTestWorld.WaitUntilAsync(() => gate.Entered == 5, TimeSpan.FromSeconds(20));
        entered.ShouldBeTrue("the throwing sink must not fail or block any of the five calls");
        gate.Release();
        var results = await Task.WhenAll(calls);

        results.All(result => result.IsSuccess).ShouldBeTrue();
        results.All(result => result.Value!.Result.Status == HealingLlmStatuses.Ok).ShouldBeTrue();
        sink.SpendCalls.ShouldBe(1);
        sink.Alerts.ShouldHaveSingleItem();
        (await world.AlertedAsync(await world.TodayAsync())).ShouldBeTrue();
        (await world.OpenReserveCountAsync()).ShouldBe(0);
    }

    /// <summary>The alert is claimed per UTC day: after crossing eighty percent once, the next day may claim and deliver again.</summary>
    [Fact]
    public async Task InvokeAsync_NewUtcDay_ClaimsAndDeliversTheAlertAgain()
    {
        var sink = new RecordingAlertSink();
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(
            _fixture, adapter: provider, capMicro: 10_000, alerts: sink);
        var tenant = world.Primary;
        var today = await world.TodayAsync();
        var yesterday = today.AddDays(-1);

        for (var i = 0; i < 16; i++)
        {
            (await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();
        }

        await world.MoveTodaySpendToYesterdayAsync(tenant.Org);
        for (var i = 0; i < 16; i++)
        {
            (await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();
        }

        sink.SpendCalls.ShouldBe(2);
        var alerts = sink.Alerts.ToArray();
        alerts.Length.ShouldBe(2);
        alerts[0].Day.ShouldBe(yesterday);
        alerts[0].SpentMicro.ShouldBe(8_000);
        alerts[1].Day.ShouldBe(today);
        alerts[1].SpentMicro.ShouldBe(8_000);
        alerts.All(alert => alert.CapMicro == 10_000 && alert.ThresholdPercent == 80).ShouldBeTrue();
        (await world.AlertedAsync(yesterday)).ShouldBeTrue();
        (await world.AlertedAsync(today)).ShouldBeTrue();
        (await world.SpendMicroAsync(yesterday)).ShouldBe(8_000);
        (await world.SpendMicroAsync(today)).ShouldBe(8_000);
        (await world.OpenReserveCountAsync()).ShouldBe(0);
    }

    /// <summary>A cost above the hold can cross eighty percent at settlement, where no later reserve would see it.</summary>
    [Fact]
    public async Task InvokeAsync_CostAboveHoldCrossingEightyPercent_DeliversTheAlertFromTheSettlement()
    {
        var sink = new RecordingAlertSink();
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.009m)));
        await using var world = await AiSpendTestWorld.StartAsync(
            _fixture, adapter: provider, capMicro: 10_000, alerts: sink);

        (await world.InvokeAsync(world.Primary, cancellationToken: TestContext.Current.CancellationToken))
            .IsSuccess.ShouldBeTrue();

        sink.SpendCalls.ShouldBe(1);
        var alert = sink.Alerts.ShouldHaveSingleItem();
        alert.SpentMicro.ShouldBe(9_000);
        (await world.AlertedAsync(await world.TodayAsync())).ShouldBeTrue();
    }
}
