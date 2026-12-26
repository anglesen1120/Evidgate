using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A ceiling published after a call was admitted still bounds that call's reservation when the hold would cross it.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiCallAdmissionLoweredCapTests(PostgresTenancyFixture fixture)
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    [Fact]
    public async Task CapLoweredAfterAdmission_BeforeReservation_IsObeyed()
    {
        var adapter = new DelegateProvider((_, _, _) =>
            Task.FromResult(AiCallAdmissionTestSupport.Metered()));
        var protector = new TestPlatformSecretProtector();
        AiSettingsPublisher? capPublisher = null;
        var lower = async (CancellationToken cancellationToken) =>
            await capPublisher!.PublishCapAsync(1_500).ConfigureAwait(false);
        await using var world = await AiSpendTestWorld.StartAsync(
            _fixture,
            adapter: adapter,
            capMicro: 10_000,
            configure: services =>
            {
                services.RemoveAll<IAiCallAdmission>();
                services.AddScoped<IAiCallAdmission>(provider => new HookedAdmission(
                    new AiCallAdmission(
                        provider.GetRequiredService<IPlatformSettings>(),
                        provider.GetRequiredService<AiModelCatalog>(),
                        provider.GetRequiredService<ISecretProvider>(),
                        provider.GetRequiredService<IOptions<HealingProviderOptions>>(),
                        provider.GetRequiredService<IOptions<HealingLlmOptions>>()),
                    lower));
            });
        await using var publisher = await AiSettingsPublisher.CreateAsync(world, protector);
        capPublisher = publisher;
        var tenant = world.Primary;

        var result = await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken);

        AiSpendTestWorld.ReasonOf(result).ShouldBe(HealingLlmRefusals.AiSpendCapReached);
        adapter.Calls.ShouldBe(0);
        var today = await world.TodayAsync();
        (await world.SpendMicroAsync(today)).ShouldBe(0);
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.CallsAsync(tenant.Org)).ShouldBeEmpty();
        (await world.CreditEntriesAsync(tenant.Org)).ShouldHaveSingleItem().Kind.ShouldBe("grant");
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
    }

    /// <summary>Lowers the cap right after the real admission returns and before the scheduler reaches reserve.</summary>
    private sealed class HookedAdmission(AiCallAdmission inner, Func<CancellationToken, Task> lower) : IAiCallAdmission
    {
        private int _lowered;

        public async Task<(AiAdmission? Admission, string? Refusal)> AdmitAsync(
            string model, CancellationToken cancellationToken)
        {
            var admitted = await inner.AdmitAsync(model, cancellationToken).ConfigureAwait(false);
            if (admitted.Admission is not null && Interlocked.Exchange(ref _lowered, 1) == 0)
            {
                await lower(cancellationToken).ConfigureAwait(false);
            }

            return admitted;
        }

        public Task<long?> CapMicroAsync(CancellationToken cancellationToken) =>
            inner.CapMicroAsync(cancellationToken);
    }
}
