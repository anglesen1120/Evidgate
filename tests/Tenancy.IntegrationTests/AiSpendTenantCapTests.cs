using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The tenant's monthly ceiling and the kill switch: both refuse before any provider request and leave no hold.</summary>
[Trait("Category", "Docker")]
public sealed class AiSpendTenantCapTests(PostgresTenancyFixture fixture)
{
    private static readonly string[] SettledKinds = { "consume", "grant", "reserve" };
    private static readonly string[] GrantOnlyKinds = { "grant" };
    private readonly PostgresTenancyFixture _fixture = fixture;

    /// <summary>
    /// A hold past the tenant's month ceiling fails with the credit-exhausted reason and reaches no provider; another
    /// tenant is untouched, and a new month starts the tenant's month counter from zero.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_TenantPeriodCap_RefusesWithCreditExhaustedAndResetsNextMonth()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenantA = world.Primary;
        var tenantB = await world.AddTenantAsync();
        var today = await world.TodayAsync();
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        await world.UpdateAccountPeriodAsync(tenantA.Org, 2_000, monthStart, 0);

        var first = await world.InvokeAsync(tenantA, cancellationToken: TestContext.Current.CancellationToken);
        first.IsSuccess.ShouldBeTrue();
        provider.Calls.ShouldBe(1);

        var refused = await world.InvokeAsync(tenantA, cancellationToken: TestContext.Current.CancellationToken);
        AiSpendTestWorld.ReasonOf(refused).ShouldBe(HealingLlmRefusals.AiCreditExhausted);
        provider.Calls.ShouldBe(1);
        (await world.AccountPeriodAsync(tenantA.Org)).ShouldBe((2_000L, monthStart, 500L));
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountAsync(tenantA.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro - 500, 0L));
        (await world.CreditEntriesAsync(tenantA.Org)).Select(entry => entry.Kind).OrderBy(kind => kind)
            .ShouldBe(SettledKinds);

        var other = await world.InvokeAsync(tenantB, cancellationToken: TestContext.Current.CancellationToken);
        other.IsSuccess.ShouldBeTrue();
        provider.Calls.ShouldBe(2);
        (await world.AccountPeriodAsync(tenantB.Org)).ShouldBe(((long?)null, monthStart, 500L));
        (await world.AccountAsync(tenantB.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro - 500, 0L));

        await world.UpdateAccountPeriodAsync(tenantA.Org, periodCapMicro: 2_000, monthStart.AddMonths(-1), periodSpentMicro: 500);
        var nextMonth = await world.InvokeAsync(tenantA, cancellationToken: TestContext.Current.CancellationToken);
        nextMonth.IsSuccess.ShouldBeTrue();
        provider.Calls.ShouldBe(3);
        (await world.AccountPeriodAsync(tenantA.Org)).ShouldBe((2_000L, monthStart, 500L));
        (await world.BudgetUsageAsync(tenantA.Project)).ShouldBe((0.001m, 20));
    }

    /// <summary>A hold larger than the tenant's whole month ceiling is refused with no hold and no provider request.</summary>
    [Fact]
    public async Task InvokeAsync_HoldLargerThanTenantCap_RefusesWithoutProviderRequest()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;
        var today = await world.TodayAsync();
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        await world.UpdateAccountPeriodAsync(tenant.Org, 1_500, monthStart, 0);

        var refused = await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken);

        AiSpendTestWorld.ReasonOf(refused).ShouldBe(HealingLlmRefusals.AiCreditExhausted);
        provider.Calls.ShouldBe(0);
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountPeriodAsync(tenant.Org)).ShouldBe((1_500L, monthStart, 0L));
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
        (await world.CreditEntriesAsync(tenant.Org)).Select(entry => entry.Kind).ShouldBe(GrantOnlyKinds);
        (await world.CallsAsync(tenant.Org)).ShouldBeEmpty();
        (await world.BudgetUsageAsync(tenant.Project)).ShouldBe((0m, 0));
        (await world.SpendMicroAsync(today)).ShouldBe(0);
    }

    /// <summary>
    /// One tenant's month has room for three holds; eight concurrent calls reach the provider exactly three times and
    /// the other five are refused with credit exhausted, leaving no open hold.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_ConcurrentCallsOverTenantCap_OnlyCallsThatFitReachProvider()
    {
        var gate = new GateProvider();
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: gate);
        var tenant = world.Primary;
        var today = await world.TodayAsync();
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        await world.UpdateAccountPeriodAsync(tenant.Org, 3 * AiSpendTestWorld.DefaultHoldMicro, monthStart, 0);

        var calls = Enumerable.Range(0, 8)
            .Select(_ => world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken))
            .ToList();
        var settled = await AiSpendTestWorld.WaitUntilAsync(
            () => calls.Count(call => call.IsCompleted) >= 5 && gate.Entered == 3,
            TimeSpan.FromSeconds(20));
        settled.ShouldBeTrue("the concurrent calls did not settle into three holds and five refusals");
        gate.Release();
        var results = await Task.WhenAll(calls);

        gate.Entered.ShouldBe(3);
        results.Count(result => result.IsSuccess).ShouldBe(3);
        results.Where(result => !result.IsSuccess)
            .ShouldAllBe(result => AiSpendTestWorld.ReasonOf(result) == HealingLlmRefusals.AiCreditExhausted);
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountPeriodAsync(tenant.Org)).ShouldBe((6_000L, monthStart, 3 * 500L));
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro - 3 * 500, 0L));
        (await world.SpendMicroAsync(today)).ShouldBe(3 * 500);
    }

    /// <summary>A stored disabled switch refuses the next call with healing_disabled: no provider request, no hold.</summary>
    [Fact]
    public async Task InvokeAsync_KillSwitchDisabled_RefusesBeforeAnyProviderRequest()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;
        await world.SeedSwitchAsync(tenant, "disabled");
        var today = await world.TodayAsync();

        var refused = await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken);

        AiSpendTestWorld.ReasonOf(refused).ShouldBe(HealingLlmRefusals.HealingDisabled);
        provider.Calls.ShouldBe(0);
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
        (await world.CreditEntriesAsync(tenant.Org)).Select(entry => entry.Kind).ShouldBe(GrantOnlyKinds);
        (await world.CallsAsync(tenant.Org)).ShouldBeEmpty();
        (await world.BudgetUsageAsync(tenant.Project)).ShouldBe((0m, 0));
        (await world.SpendMicroAsync(today)).ShouldBe(0);
    }

    /// <summary>
    /// A switch turned off while the first attempt is in flight stops the planned retry: the provider is reached once,
    /// the retry's hold is not taken and the first attempt's reserve is settled, leaving no open hold.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_SwitchDisabledBeforeRetry_StopsRetryAndLeavesNoHold()
    {
        AiSpendTestWorld? started = null;
        var attempts = 0;
        var provider = new DelegateProvider(async (_, _, _) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                await started!.SeedSwitchAsync(started.Primary, "disabled");
                return new HealingLlmResult(HealingLlmStatuses.Ok, """{"checklist":"not-an-array"}""", 10, 0.0005m);
            }

            return new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m);
        });
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        started = world;
        var tenant = world.Primary;
        var today = await world.TodayAsync();

        var result = await world.InvokeAsync(
            tenant,
            AiSpendTestWorld.Request(tenant.Project, AiSpendTestWorld.ChecklistSchema),
            TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        result.Value!.Result.Status.ShouldBe(HealingLlmStatuses.SchemaViolation);
        provider.Calls.ShouldBe(1);
        var row = (await world.CallsAsync(tenant.Org)).ShouldHaveSingleItem();
        row.Attempt.ShouldBe(1);
        row.Status.ShouldBe(HealingLlmStatuses.SchemaViolation);
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
        (await world.BudgetUsageAsync(tenant.Project)).ShouldBe((0.0005m, 10));
        (await world.SpendMicroAsync(today)).ShouldBe(500);
        (await world.CreditEntriesAsync(tenant.Org)).Select(entry => entry.Kind).OrderBy(kind => kind)
            .ShouldBe(["grant", "refund", "reserve"]);
    }
}
