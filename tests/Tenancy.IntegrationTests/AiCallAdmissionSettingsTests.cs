using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A published configuration that cannot be read or does not contain the model refuses before any hold, provider
/// request or environment-key fallback.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiCallAdmissionSettingsTests(PostgresTenancyFixture fixture)
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    [Fact]
    public async Task UnreadablePublishedPointer_RefusesWithoutHoldOrEnvironmentFallback()
    {
        var adapter = new DelegateProvider((_, _, _) =>
            Task.FromResult(AiCallAdmissionTestSupport.Metered()));
        var protector = new TestPlatformSecretProtector();
        var environment = new CountingSecretStore("env-key");
        await using var world = await AiCallAdmissionTestSupport.StartHttpWorldAsync(
            _fixture, protector, adapter, MessagesApiFixtures.PricedAt(("model-a", 1_000)), environment);
        await using var publisher = await AiSettingsPublisher.CreateAsync(world, protector);
        await publisher.CorruptPointerAsync(AiSettingsContract.Group);
        var tenant = world.Primary;

        var result = await world.InvokeAsync(
            tenant,
            AiCallAdmissionTestSupport.Request(tenant.Project, "model-a"),
            cancellationToken: TestContext.Current.CancellationToken);

        AiSpendTestWorld.ReasonOf(result).ShouldBe(HealingLlmRefusals.HealingUnavailable);
        adapter.Calls.ShouldBe(0);
        environment.Reads.ShouldBe(0);
        await AssertNothingHeldAsync(world, tenant);
    }

    [Fact]
    public async Task UnreadablePublishedKey_RefusesWithoutHoldOrEnvironmentFallback()
    {
        var adapter = new DelegateProvider((_, _, _) =>
            Task.FromResult(AiCallAdmissionTestSupport.Metered()));
        var protector = new TestPlatformSecretProtector();
        var environment = new CountingSecretStore("env-key");
        await using var world = await AiCallAdmissionTestSupport.StartHttpWorldAsync(
            _fixture, protector, adapter, MessagesApiFixtures.PricedAt(("model-a", 1_000)), environment);
        await using var publisher = await AiSettingsPublisher.CreateAsync(world, protector);
        await publisher.PublishModelsAsync("model-a", "model-a", unreadableKey: true);
        var tenant = world.Primary;

        var result = await world.InvokeAsync(
            tenant,
            AiCallAdmissionTestSupport.Request(tenant.Project, "model-a"),
            cancellationToken: TestContext.Current.CancellationToken);

        AiSpendTestWorld.ReasonOf(result).ShouldBe(HealingLlmRefusals.HealingUnavailable);
        adapter.Calls.ShouldBe(0);
        environment.Reads.ShouldBe(0);
        await AssertNothingHeldAsync(world, tenant);
    }

    [Fact]
    public async Task ModelMissingFromInstalledCatalog_RefusesWithoutHoldOrProviderRequest()
    {
        var adapter = new DelegateProvider((_, _, _) =>
            Task.FromResult(AiCallAdmissionTestSupport.Metered()));
        var protector = new TestPlatformSecretProtector();
        var environment = new CountingSecretStore("env-key");
        await using var world = await AiCallAdmissionTestSupport.StartHttpWorldAsync(
            _fixture, protector, adapter, MessagesApiFixtures.PricedAt(("model-a", 1_000)), environment);
        var tenant = world.Primary;

        var result = await world.InvokeAsync(
            tenant,
            AiCallAdmissionTestSupport.Request(tenant.Project, "model-not-installed"),
            cancellationToken: TestContext.Current.CancellationToken);

        AiSpendTestWorld.ReasonOf(result).ShouldBe(HealingLlmRefusals.ModelNotSupported);
        adapter.Calls.ShouldBe(0);
        environment.Reads.ShouldBe(0);
        await AssertNothingHeldAsync(world, tenant);
    }

    private static async Task AssertNothingHeldAsync(AiSpendTestWorld world, AiSpendTestWorld.Tenant tenant)
    {
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.SpendMicroAsync(await world.TodayAsync())).ShouldBe(0);
        (await world.CallsAsync(tenant.Org)).ShouldBeEmpty();
        (await world.IntentsAsync(tenant.Org)).ShouldBeEmpty();
        (await world.CreditEntriesAsync(tenant.Org)).ShouldHaveSingleItem().Kind.ShouldBe("grant");
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
    }
}
