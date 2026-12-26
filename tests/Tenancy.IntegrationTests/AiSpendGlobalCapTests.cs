using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The platform's daily ceiling: concurrent reserves cannot overspend it, a refused call spends nothing, and a refund
/// returns its unused hold to the day the hold was taken.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiSpendGlobalCapTests(PostgresTenancyFixture fixture)
{
    private static readonly string[] SettledKinds = { "consume", "grant", "reserve" };
    private static readonly string[] GrantOnlyKinds = { "grant" };
    private readonly PostgresTenancyFixture _fixture = fixture;

    /// <summary>
    /// Twenty concurrent calls race for a ceiling one micro-credit short of a fourth hold. The database check and add
    /// are one statement, so exactly three reach the provider and the rest are refused with no request and no hold.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_ConcurrentCallsOverGlobalCap_OnlyCallsThatFitReachProvider()
    {
        var gate = new GateProvider();
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: gate, capMicro: 7_999);
        var tenants = new List<AiSpendTestWorld.Tenant> { world.Primary };
        for (var i = 0; i < 19; i++)
        {
            tenants.Add(await world.AddTenantAsync());
        }

        var calls = tenants
            .Select(tenant => world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken))
            .ToList();
        var settled = await AiSpendTestWorld.WaitUntilAsync(
            () => calls.Count(call => call.IsCompleted) >= 17
                  || (gate.Entered >= 3 && calls.Count(call => call.IsCompleted) >= calls.Count - gate.Entered),
            TimeSpan.FromSeconds(20));
        settled.ShouldBeTrue("the concurrent calls did not settle into three holds and seventeen refusals");
        gate.Release();
        var results = await Task.WhenAll(calls);

        gate.Entered.ShouldBe(3);
        results.Count(result => result.IsSuccess).ShouldBe(3);
        foreach (var (result, tenant) in results.Zip(tenants))
        {
            if (result.IsSuccess)
            {
                result.Value!.Result.Status.ShouldBe(HealingLlmStatuses.Ok);
                (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro - 500, 0L));
                (await world.CreditEntriesAsync(tenant.Org)).Select(entry => entry.Kind).OrderBy(kind => kind)
                    .ShouldBe(SettledKinds);
                (await world.BudgetUsageAsync(tenant.Project)).ShouldBe((0.0005m, 10));
            }
            else
            {
                AiSpendTestWorld.ReasonOf(result).ShouldBe(HealingLlmRefusals.AiSpendCapReached);
                (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
                (await world.CreditEntriesAsync(tenant.Org)).Select(entry => entry.Kind).ShouldBe(GrantOnlyKinds);
                (await world.BudgetUsageAsync(tenant.Project)).ShouldBe((0m, 0));
            }
        }

        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.SpendMicroAsync(await world.TodayAsync())).ShouldBe(3 * 500);
    }

    /// <summary>A hold larger than the day's whole ceiling is refused with no hold, no provider request and no spend.</summary>
    [Fact]
    public async Task InvokeAsync_HoldLargerThanGlobalCap_RefusesWithoutProviderRequest()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider, capMicro: 1_500);
        var tenant = world.Primary;
        var today = await world.TodayAsync();

        var refused = await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken);

        AiSpendTestWorld.ReasonOf(refused).ShouldBe(HealingLlmRefusals.AiSpendCapReached);
        provider.Calls.ShouldBe(0);
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
        (await world.CreditEntriesAsync(tenant.Org)).Select(entry => entry.Kind).ShouldBe(GrantOnlyKinds);
        (await world.CallsAsync(tenant.Org)).ShouldBeEmpty();
        (await world.IntentsAsync(tenant.Org)).ShouldBeEmpty();
        (await world.BudgetUsageAsync(tenant.Project)).ShouldBe((0m, 0));
        (await world.SpendMicroAsync(today)).ShouldBe(0);
    }

    /// <summary>
    /// A call that settles as not-sent gives the whole hold back to the UTC day the reserve was taken on, even when the
    /// settlement lands on another day, so the old day's counter does not keep the charge.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_NotSentAfterHold_RefundsToTheDayTheHoldWasTaken()
    {
        var gate = new GateProvider { Failure = new HealingLlmNotSentException("refused before send") };
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: gate, capMicro: 2_000);
        var tenant = world.Primary;
        var today = await world.TodayAsync();
        var yesterday = today.AddDays(-1);

        var call = world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken);
        (await AiSpendTestWorld.WaitUntilAsync(() => gate.Entered == 1, TimeSpan.FromSeconds(20))).ShouldBeTrue();
        await world.MoveTodaySpendToYesterdayAsync(tenant.Org);
        gate.Release();
        var result = await call;

        result.IsSuccess.ShouldBeTrue();
        result.Value!.Result.Status.ShouldBe(HealingLlmStatuses.Error);
        (await world.SpendMicroAsync(yesterday)).ShouldBe(0);
        (await world.SpendMicroAsync(today)).ShouldBe(0);
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
        (await world.BudgetUsageAsync(tenant.Project)).ShouldBe((0m, 0));
        var row = (await world.CallsAsync(tenant.Org)).ShouldHaveSingleItem();
        row.Status.ShouldBe(HealingLlmStatuses.Error);
        row.CostMicro.ShouldBe(0);
        row.UnavailableReason.ShouldBeNull();
    }

    /// <summary>
    /// A metered call below its hold frees the unused part of the day's counter: with a ceiling that fits one hold plus
    /// the metered cost, a second call fits only because the first returned its unused hold.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_MeteredBelowHold_FreesRoomForTheNextReserve()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider, capMicro: 2_500);
        var tenant = world.Primary;
        var today = await world.TodayAsync();

        var first = await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken);
        first.IsSuccess.ShouldBeTrue();
        (await world.SpendMicroAsync(today)).ShouldBe(500);

        var second = await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken);
        second.IsSuccess.ShouldBeTrue();
        second.Value!.Result.Status.ShouldBe(HealingLlmStatuses.Ok);
        provider.Calls.ShouldBe(2);
        (await world.SpendMicroAsync(today)).ShouldBe(1_000);
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro - 1_000, 0L));
    }

    /// <summary>
    /// The audit append shortens the transaction's lock wait; a reserve behind a slow holder of the shared daily row
    /// still waits for it instead of failing.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_DailyRowHeldLongerThanTheAuditLockWait_StillReservesAndSettles()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider, capMicro: 10_000);
        var token = TestContext.Current.CancellationToken;
        var today = await world.TodayAsync();
        await world.ExecuteAsync($"insert into public.ai_spend_global (day, spent_micro) values ('{today:yyyy-MM-dd}', 0)");

        Task<Result<HealingLlmInvocation>> call;
        await using (var holder = await TenantScope.BeginAsync(world.OwnerConnectionString))
        {
            await holder.ExecuteAsync("update public.ai_spend_global set spent_micro = spent_micro");
            call = world.InvokeAsync(world.Primary, cancellationToken: token);
            using var blockedBy = CancellationTokenSource.CreateLinkedTokenSource(token);
            blockedBy.CancelAfter(TimeSpan.FromSeconds(20));
            while (await world.ScalarAsync<long>(
                "select count(*) from pg_stat_activity where datname = current_database() "
                + "and wait_event_type = 'Lock' and pid <> pg_backend_pid()") == 0)
            {
                call.IsCompleted.ShouldBeFalse("the reserve must be waiting on the held row");
                await Task.Delay(20, blockedBy.Token);
            }

            // The length of the wait is what is under test: outlast the audit append's two-second lock_timeout.
            await Task.Delay(TimeSpan.FromMilliseconds(2500), token);
            await holder.CommitAsync();
        }

        (await call).IsSuccess.ShouldBeTrue();
        provider.Calls.ShouldBe(1);
        (await world.SpendMicroAsync(today)).ShouldBe(500);
    }
}
