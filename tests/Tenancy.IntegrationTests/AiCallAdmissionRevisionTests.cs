using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A call admitted before a published revision changes the models, key or price keeps what it was admitted with until
/// it ends; the next call takes the new revision.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiCallAdmissionRevisionTests(PostgresTenancyFixture fixture)
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    [Fact]
    public async Task InFlightCall_PublishedRevision_KeepsAdmittedModelKeyAndPrice()
    {
        const string oldModel = "model-old";
        const string newModel = "model-new";
        var provider = new RecordingGateProvider();
        var protector = new TestPlatformSecretProtector();
        await using var world = await AiCallAdmissionTestSupport.StartHttpWorldAsync(
            _fixture,
            protector,
            provider,
            $"{oldModel}=1000,{newModel}=2500",
            new CountingSecretStore("env-key"));
        await using var publisher = await AiSettingsPublisher.CreateAsync(world, protector);
        await publisher.PublishModelsAsync(oldModel, oldModel, "key-old");
        var tenant = world.Primary;

        var call = world.InvokeAsync(
            tenant,
            AiCallAdmissionTestSupport.Request(tenant.Project, oldModel),
            cancellationToken: TestContext.Current.CancellationToken);
        (await AiSpendTestWorld.WaitUntilAsync(() => provider.Entered, TimeSpan.FromSeconds(20))).ShouldBeTrue();
        await publisher.PublishModelsAsync(newModel, newModel, "key-new");
        provider.Release();
        var result = await call;

        result.IsSuccess.ShouldBeTrue();
        result.Value!.Result.Status.ShouldBe(HealingLlmStatuses.Ok);
        provider.Requests.ShouldHaveSingleItem().Model.ShouldBe(oldModel);
        var first = provider.Requests[0];
        first.Credential.ShouldNotBeNull();
        first.Credential!.Value.ShouldBe("key-old");
        (await world.ScalarAsync<string>(
            $"select model from public.healing_llm_call where org_id = '{tenant.Org:D}'")).ShouldBe(oldModel);
        (await world.ScalarAsync<long>(
            $"select amount_micro from public.ai_credit_entry where org_id = '{tenant.Org:D}' and kind = 'reserve'"))
            .ShouldBe(2_000);

        var next = await world.InvokeAsync(
            tenant,
            AiCallAdmissionTestSupport.Request(tenant.Project, newModel),
            cancellationToken: TestContext.Current.CancellationToken);

        next.IsSuccess.ShouldBeTrue();
        provider.Requests.Count.ShouldBe(2);
        provider.Requests[1].Model.ShouldBe(newModel);
        provider.Requests[1].Credential.ShouldNotBeNull();
        provider.Requests[1].Credential!.Value.ShouldBe("key-new");
        (await world.ScalarAsync<long>(
            $"""
            select amount_micro from public.ai_credit_entry
             where org_id = '{tenant.Org:D}' and kind = 'reserve'
             order by created_at desc, id desc limit 1
            """)).ShouldBe(5_000);
    }
}
