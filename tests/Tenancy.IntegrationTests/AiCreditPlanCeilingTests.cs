using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Domain;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.AiCreditTestWorld;

namespace Tenancy.IntegrationTests;

/// <summary>The plan ceiling binds new holds only: what was held before a downgrade still settles, once.</summary>
[Trait("Category", "Docker")]
public sealed class AiCreditPlanCeilingTests
{
    private readonly PostgresTenancyFixture _fixture;

    public AiCreditPlanCeilingTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task AHoldMadeBeforeADowngrade_SettlesExactlyOnce_AndNoNewHoldFits()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 1_000));
        await PlanCeilingSeed.AssignAsync(_fixture, world.Database, world.Org, 1_000);
        var held = await world.SeedCallAsync();
        var later = await world.SeedCallAsync();
        (await world.MeterScopeAsync((meter, ct) => meter.ReserveAsync(world.Org, world.Project, held, 300, ct)))
            .IsSuccess.ShouldBeTrue();

        await PlanCeilingSeed.AssignAsync(_fixture, world.Database, world.Org, 0);

        (await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, held, 300, 200, 200, ct)))
            .ShouldBeTrue();
        var settled = await world.AccountIsFoldAsync();
        settled.ShouldBe("800|0");
        (await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, held, 300, 200, 200, ct)))
            .ShouldBeTrue("a replay of the same settlement writes nothing");
        (await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, held, 300, 0, 0, ct)))
            .ShouldBeFalse();
        (await world.AccountIsFoldAsync()).ShouldBe(settled);

        var refused = await world.MeterScopeAsync(
            (meter, ct) => meter.ReserveAsync(world.Org, world.Project, later, 1, ct));
        refused.IsSuccess.ShouldBeFalse();
        (await world.AccountIsFoldAsync()).ShouldBe(settled);
    }
}
