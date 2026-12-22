using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The reaper's scan reads only open holds: settled reserves leave no row there, so a growing call history does not
/// widen the scan.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiSpendReaperScanTests(PostgresTenancyFixture fixture)
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    /// <summary>
    /// Settled calls leave no open reserve and one intentionally open hold is the only row the sweep function returns,
    /// even after more settled calls grow the call and entry history.
    /// </summary>
    [Fact]
    public async Task StaleReserves_OnlyOpenHoldsAreScannedRegardlessOfSettledHistory()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;
        for (var i = 0; i < 2; i++)
        {
            (await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken))
                .IsSuccess.ShouldBeTrue();
        }

        (await world.OpenReserveCountAsync()).ShouldBe(0);
        var openCallId = Guid.CreateVersion7();
        var appended = await world.InTenantAsync(tenant, async (provider, cancellationToken) =>
            await provider.GetRequiredService<IAiCreditMeter>()
                .ReserveAsync(tenant.Org, tenant.Project, openCallId, 2_000, cancellationToken));
        appended.IsSuccess.ShouldBeTrue();
        (await world.OpenReserveCountAsync()).ShouldBe(1);
        await world.ExecuteAsync($"""
            update public.ai_credit_open_reserve set reserved_at = now() - interval '1 hour'
             where org_id = '{tenant.Org:D}';
            """);

        var stale = await world.StaleReservesAsync(DateTimeOffset.UtcNow.AddHours(1), 1_000);

        stale.ShouldBe(new[] { (tenant.Org, tenant.Project, openCallId, 2_000L) });
        (await world.CallsAsync(tenant.Org)).Count.ShouldBe(2);
        (await world.CreditEntriesAsync(tenant.Org)).Count.ShouldBe(6);

        for (var i = 0; i < 3; i++)
        {
            (await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken))
                .IsSuccess.ShouldBeTrue();
        }

        (await world.CallsAsync(tenant.Org)).Count.ShouldBe(5);
        (await world.CreditEntriesAsync(tenant.Org)).Count.ShouldBe(12);
        (await world.OpenReserveCountAsync()).ShouldBe(1);
        (await world.StaleReservesAsync(DateTimeOffset.UtcNow.AddHours(1), 1_000))
            .ShouldBe(new[] { (tenant.Org, tenant.Project, openCallId, 2_000L) });
    }
}
