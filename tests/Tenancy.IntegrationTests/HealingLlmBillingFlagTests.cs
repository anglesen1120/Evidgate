using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// What the gateway charges, repeats and reports for each thing an adapter can say about billing, and that the hold it
/// takes follows the output ceiling it sends.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HealingLlmBillingFlagTests(PostgresTenancyFixture fixture)
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    [Fact]
    public async Task ConnectionLostAfterSending_CountsTheEstimateForThePlatformAndChargesTheTenantNothing()
    {
        await using var world = await AiSpendTestWorld.StartAsync(
            _fixture, adapter: Answering(new HealingLlmResult(HealingLlmStatuses.Error, null, 0, 0m)));
        var tenant = world.Primary;

        await InvokeAsync(world, tenant);

        (await world.SpendMicroAsync(await world.TodayAsync())).ShouldBe(AiSpendTestWorld.DefaultHoldMicro / 2);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
    }

    [Fact]
    public async Task UnbilledRefusal_CountsNothingAnywhere()
    {
        await using var world = await AiSpendTestWorld.StartAsync(
            _fixture, adapter: Answering(new HealingLlmResult(HealingLlmStatuses.Error, null, 0, 0m) { Unbilled = true }));
        var tenant = world.Primary;

        await InvokeAsync(world, tenant);

        (await world.SpendMicroAsync(await world.TodayAsync())).ShouldBe(0);
        (await world.BudgetUsageAsync(tenant.Project)).ShouldBe((0m, 0));
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
    }

    [Fact]
    public async Task ProviderAccountRefusal_AlertsOnceUntilACallSucceedsAgain()
    {
        var refused = new HealingLlmResult(HealingLlmStatuses.Error, null, 0, 0m)
        {
            Unbilled = true,
            ProviderAccount = true,
        };
        var alerts = new RecordingAlertSink();
        var adapter = new DelegateProvider((_, call, _) =>
            Task.FromResult(call == 3 ? AiCallAdmissionTestSupport.Metered() : refused));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: adapter, alerts: alerts);
        var tenant = world.Primary;

        AiSpendTestWorld.ReasonOf(await InvokeAsync(world, tenant)).ShouldBe(HealingLlmRefusals.HealingUnavailable);
        AiSpendTestWorld.ReasonOf(await InvokeAsync(world, tenant)).ShouldBe(HealingLlmRefusals.HealingUnavailable);
        alerts.ProviderAccountCalls.ShouldBe(1);

        (await InvokeAsync(world, tenant)).IsSuccess.ShouldBeTrue();
        await InvokeAsync(world, tenant);

        alerts.ProviderAccountCalls.ShouldBe(2);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task CutOffAnswer_IsNeverAcceptedAndOnlyRepeatedWhenAnotherAnswerCouldDiffer(bool final, int calls)
    {
        var adapter = Answering(new HealingLlmResult(HealingLlmStatuses.SchemaViolation, AiSpendTestWorld.Answer, 10, 0.0005m)
        {
            Final = final,
            StopReason = "max_tokens",
        });
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: adapter);

        var result = await InvokeAsync(world, world.Primary);

        adapter.Calls.ShouldBe(calls);
        result.Value!.Result.Status.ShouldBe(HealingLlmStatuses.SchemaViolation);
        result.Value.Result.Content.ShouldBeNull();
    }

    [Theory]
    [InlineData(500, 1_000)]
    [InlineData(1_000, 2_000)]
    public async Task Hold_FollowsTheOutputCeilingThatIsSent(int ceiling, long reserved)
    {
        await using var world = await AiSpendTestWorld.StartAsync(
            _fixture,
            adapter: Answering(AiCallAdmissionTestSupport.Metered()),
            provider: HealingProviderSelection.Anthropic,
            environmentName: "Production",
            baseAddress: "https://provider.invalid/v1/",
            apiKeySecret: SecretNames.HealingLlmApiKey,
            secrets: new TestSecretStore("test-key"),
            configure: services =>
                services.Configure<HealingLlmOptions>(options => options.ReservedOutputTokens = ceiling));
        var tenant = world.Primary;

        (await InvokeAsync(world, tenant)).IsSuccess.ShouldBeTrue();

        (await world.ScalarAsync<long>(
            $"select amount_micro from public.ai_credit_entry where org_id = '{tenant.Org:D}' and kind = 'reserve'"))
            .ShouldBe(reserved);
    }

    private static DelegateProvider Answering(HealingLlmResult result) => new((_, _, _) => Task.FromResult(result));

    private static Task<Result<HealingLlmInvocation>> InvokeAsync(
        AiSpendTestWorld world, AiSpendTestWorld.Tenant tenant) =>
        world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken);
}
