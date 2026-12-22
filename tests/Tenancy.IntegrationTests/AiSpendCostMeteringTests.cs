using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The metered cost of an attempt: the provider's number when reported, and when it is absent the row says why there is
/// none instead of storing a misleading zero.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiSpendCostMeteringTests(PostgresTenancyFixture fixture)
{
    private static readonly string[] SettledKinds = { "consume", "grant", "reserve" };
    private static readonly string[] RefundedKinds = { "grant", "refund", "reserve" };
    private readonly PostgresTenancyFixture _fixture = fixture;

    /// <summary>A metered success stores the provider's cost in micro-credit and leaves the reason empty.</summary>
    [Fact]
    public async Task InvokeAsync_MeteredSuccess_StoresCostMicro()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;

        var result = await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        var row = (await world.CallsAsync(tenant.Org)).ShouldHaveSingleItem();
        row.Status.ShouldBe(HealingLlmStatuses.Ok);
        row.Tokens.ShouldBe(10);
        row.Cost.ShouldBe(0.0005m);
        row.CostMicro.ShouldBe(500);
        row.UnavailableReason.ShouldBeNull();
        (await world.SpendMicroAsync(await world.TodayAsync())).ShouldBe(500);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro - 500, 0L));
    }

    /// <summary>
    /// A provider that reports usage but no cost stores no cost number and the provider-reported reason; the credit
    /// estimate is still consumed and the hold is released.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_ProviderReportsNoCost_StoresNullCostMicroWithProviderReportedNoCost()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;

        var result = await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        var row = (await world.CallsAsync(tenant.Org)).ShouldHaveSingleItem();
        row.Status.ShouldBe(HealingLlmStatuses.Ok);
        row.Tokens.ShouldBe(10);
        row.Cost.ShouldBe(0m);
        row.CostMicro.ShouldBeNull();
        row.UnavailableReason.ShouldBe("provider_reported_no_cost");
        row.OptinId.ShouldBe(tenant.OptInId);
        row.RequestHash.ShouldStartWith("sha256:");
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro - 1_000, 0L));
    }

    /// <summary>
    /// A transport fault after the request reached the provider stores no cost number with the unknown-outcome reason
    /// and keeps the transfer proof on the error row.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_TransportErrorAfterSend_StoresNullCostMicroWithOutcomeUnknown()
    {
        var provider = new DelegateProvider((_, _, _) =>
            throw new HttpRequestException("connection reset after send"));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;

        await Should.ThrowAsync<HttpRequestException>(async () =>
            await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken));

        provider.Calls.ShouldBe(1);
        var row = (await world.CallsAsync(tenant.Org)).ShouldHaveSingleItem();
        row.Status.ShouldBe(HealingLlmStatuses.Error);
        row.CostMicro.ShouldBeNull();
        row.UnavailableReason.ShouldBe("outcome_unknown");
        row.OptinId.ShouldBe(tenant.OptInId);
        row.RequestHash.ShouldStartWith("sha256:");
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
        (await world.SpendMicroAsync(await world.TodayAsync())).ShouldBe(1_000);
    }

    /// <summary>
    /// An attempt refused before the send stores a true zero cost with no reason, and the whole hold is refunded.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_NotSent_StoresZeroCostMicroWithNullReason()
    {
        var provider = new DelegateProvider((_, _, _) =>
            throw new HealingLlmNotSentException("refused before the send"));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;

        var result = await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        result.Value!.Result.Status.ShouldBe(HealingLlmStatuses.Error);
        var row = (await world.CallsAsync(tenant.Org)).ShouldHaveSingleItem();
        row.Status.ShouldBe(HealingLlmStatuses.Error);
        row.Tokens.ShouldBe(0);
        row.Cost.ShouldBe(0m);
        row.CostMicro.ShouldBe(0);
        row.UnavailableReason.ShouldBeNull();
        row.OptinId.ShouldBeNull();
        row.RequestHash.ShouldBeNull();
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
        (await world.SpendMicroAsync(await world.TodayAsync())).ShouldBe(0);
    }

    /// <summary>
    /// A sent attempt whose outcome is unknown (timeout, error status or a thrown send) keeps the per-attempt estimate
    /// on the platform's daily counter while the tenant's credit hold is refunded whole.
    /// </summary>
    [Theory]
    [InlineData("timeout")]
    [InlineData("error")]
    [InlineData("thrown")]
    public async Task InvokeAsync_SentWithoutAnAnswer_KeepsEstimateOnPlatformAndRefundsTenant(string outcome)
    {
        var provider = new DelegateProvider((_, _, _) => outcome switch
        {
            "timeout" => Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Timeout, null, 0, 0m)),
            "error" => Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Error, null, 0, 0m)),
            _ => throw new HttpRequestException("connection reset after send"),
        });
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;
        var holdTokens = ((AiSpendTestWorld.Payload.Length / 4) + 1) + new HealingLlmOptions().ReservedOutputTokens;

        if (outcome == "thrown")
        {
            await Should.ThrowAsync<HttpRequestException>(async () =>
                await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken));
        }
        else
        {
            var result = await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken);
            result.IsSuccess.ShouldBeTrue();
            result.Value!.Result.Status.ShouldBe(outcome == "timeout" ? HealingLlmStatuses.Timeout : HealingLlmStatuses.Error);
        }

        provider.Calls.ShouldBe(1);
        var row = (await world.CallsAsync(tenant.Org)).ShouldHaveSingleItem();
        row.CostMicro.ShouldBeNull();
        row.UnavailableReason.ShouldBe("outcome_unknown");
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
        (await world.BudgetUsageAsync(tenant.Project)).ShouldBe((0.001m, holdTokens));
        (await world.SpendMicroAsync(await world.TodayAsync())).ShouldBe(1_000);
        (await world.CreditEntriesAsync(tenant.Org)).Select(entry => entry.Kind).OrderBy(kind => kind)
            .ShouldBe(RefundedKinds);
    }

    /// <summary>
    /// A provider cost above the hold lands on the platform's daily counter in full, while the tenant debit stays
    /// clamped to the hold it reserved.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_ReportedCostAboveHold_AddsFullCostToPlatformAndClampsTheTenantDebit()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;

        var result = await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        var row = (await world.CallsAsync(tenant.Org)).ShouldHaveSingleItem();
        row.CostMicro.ShouldBe(5_000);
        (await world.SpendMicroAsync(await world.TodayAsync())).ShouldBe(5_000);
        (await world.AccountAsync(tenant.Org))
            .ShouldBe((AiSpendTestWorld.DefaultGrantMicro - AiSpendTestWorld.DefaultHoldMicro, 0L));
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.BudgetUsageAsync(tenant.Project)).ShouldBe((0.005m, 10));
        (await world.CreditEntriesAsync(tenant.Org)).Select(entry => entry.Kind).OrderBy(kind => kind)
            .ShouldBe(SettledKinds);
    }
}
