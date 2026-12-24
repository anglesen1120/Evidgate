using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class HealingLlmGatewayTests
{
    /// <summary>A plan ceiling never stands in for credit, and credit never lifts a plan ceiling.</summary>
    [Fact]
    public async Task InvokeHealingLlm_UnderAPlan_NeedsBothCreditAndRoomUnderTheCeiling()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var provider = new StubProvider(_ => new HealingLlmResult(HealingLlmStatuses.Ok, CreditOk, 12, 0.01m));
        void UseProvider(IServiceCollection services) =>
            services.Replace(ServiceDescriptor.Singleton<IHealingLlmProvider>(provider));

        // A rich plan and no credit.
        await using var unfunded = await StartAsync(UseProvider, creditMicro: null);
        await PlanCeilingSeed.AssignAsync(_fixture, database, unfunded.Org, 1_000_000_000);
        await ShouldBeRefusedBeforeTheProviderAsync(unfunded, provider);
        (await ReadCreditSnapshotAsync(unfunded)).Entries.ShouldBeEmpty("a plan grants no credit of its own");

        // Credit and a ceiling the hold does not fit under; then one it fits.
        await using var funded = await StartAsync(UseProvider);
        await PlanCeilingSeed.AssignAsync(_fixture, database, funded.Org, CreditReserveMicro - 1);
        await ShouldBeRefusedBeforeTheProviderAsync(funded, provider);
        (await ReadCreditSnapshotAsync(funded)).Entries.ShouldAllBe(entry => entry.Kind == "grant");

        await PlanCeilingSeed.AssignAsync(_fixture, database, funded.Org, CreditReserveMicro);
        await InvokeAsync(funded, AuthoringRequest(funded.Project));
        provider.Calls.ShouldBe(1);
    }

    private async Task ShouldBeRefusedBeforeTheProviderAsync(World world, StubProvider provider)
    {
        await SeedBudgetAsync(world, capCost: 1.0m, capTokens: 100_000, usedCost: 0m, usedTokens: 0);

        var result = await InvokeRawAsync(
            world, AuthoringRequest(world.Project), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeFalse();
        result.Error!.Details.ShouldHaveSingleItem().Reason.ShouldBe(HealingLlmRefusals.AiCreditExhausted);
        provider.Calls.ShouldBe(0);
        (await ReadCallsAsync(world)).ShouldBeEmpty();
        (await UsedAsync(world)).ShouldBe((0m, 0));
    }
}
