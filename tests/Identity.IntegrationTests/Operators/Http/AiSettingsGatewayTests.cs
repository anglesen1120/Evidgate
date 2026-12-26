using System.Net;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Published models and key drive the next gateway admission on every host without a restart.</summary>
[Trait("Category", "Docker")]
public sealed partial class AiSettingsGatewayTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task Published_models_and_key_drive_the_next_admitted_call_on_both_hosts_without_restart()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handlerA = new FakeProviderHandler();
        var handlerB = new FakeProviderHandler();
        var envKey = AiSettingsDefaults.Marker("env");
        var hostA = world.NewHost(AiSettingsDefaults.HostConfig(handlerA, AiSettingsDefaults.Config(envKey)));
        var hostB = world.NewHost(AiSettingsDefaults.HostConfig(
            handlerB, AiSettingsDefaults.Config(envKey), listen: false, poll: TimeSpan.FromHours(1)));
        var actor = await world.SignInOperatorAsync(hostA);
        var tenant = await AiSettingsGateway.SeedTenantAsync(hostA);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);

        (await AiSettingsGateway.InvokeAdmittedAsync(hostA, tenant, AiSettingsDefaults.BaselineSmall))
            .Status.ShouldBe(HealingLlmStatuses.Ok);
        (await AiSettingsGateway.InvokeAdmittedAsync(hostB, tenant, AiSettingsDefaults.BaselineLarge))
            .Status.ShouldBe(HealingLlmStatuses.Ok);
        handlerA.GatewayCalls[^1].Key.ShouldBe(envKey);
        handlerA.GatewayCalls[^1].Model.ShouldBe(AiSettingsDefaults.BaselineSmall);
        handlerB.GatewayCalls[^1].Key.ShouldBe(envKey);
        handlerB.GatewayCalls[^1].Model.ShouldBe(AiSettingsDefaults.BaselineLarge);

        var newKey = AiSettingsDefaults.Marker("rotated");
        var published = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(baseline),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            newKey);
        published.Status.ShouldBe(HttpStatusCode.OK);
        var checkedCall = handlerA.KeyChecks.Where(call => call.Key == newKey).ShouldHaveSingleItem();
        checkedCall.Model.ShouldBe(AiSettingsDefaults.NewSmall);
        checkedCall.MaxTokens.ShouldBe(16);

        (await AiSettingsGateway.InvokeAdmittedAsync(hostA, tenant, AiSettingsDefaults.NewSmall))
            .Status.ShouldBe(HealingLlmStatuses.Ok);
        (await AiSettingsGateway.InvokeAdmittedAsync(hostB, tenant, AiSettingsDefaults.NewLarge))
            .Status.ShouldBe(HealingLlmStatuses.Ok);
        handlerA.GatewayCalls[^1].Key.ShouldBe(newKey);
        handlerA.GatewayCalls[^1].Model.ShouldBe(AiSettingsDefaults.NewSmall);
        handlerB.GatewayCalls[^1].Key.ShouldBe(newKey);
        handlerB.GatewayCalls[^1].Model.ShouldBe(AiSettingsDefaults.NewLarge);
        handlerB.KeyChecks.ShouldBeEmpty();
    }

    [Fact]
    public async Task Publishing_only_a_model_keeps_the_active_key_version()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new FakeProviderHandler();
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var tenant = await AiSettingsGateway.SeedTenantAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        var key = AiSettingsDefaults.Marker("kept");
        var first = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(baseline),
            AiSettingsDefaults.BaselineSmall,
            AiSettingsDefaults.BaselineLarge,
            key);
        first.Status.ShouldBe(HttpStatusCode.OK);
        var secret = await AiSettingsDb.ActiveSecretIdAsync(world.Database);

        var second = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(await AiSettingsHttp.ViewAiAsync(actor)),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge);

        second.Status.ShouldBe(HttpStatusCode.OK);
        (await AiSettingsDb.ActiveSecretIdAsync(world.Database)).ShouldBe(secret);
        (await AiSettingsGateway.InvokeAdmittedAsync(host, tenant, AiSettingsDefaults.NewSmall))
            .Status.ShouldBe(HealingLlmStatuses.Ok);
        handler.GatewayCalls[^1].Key.ShouldBe(key);
        handler.GatewayCalls[^1].Model.ShouldBe(AiSettingsDefaults.NewSmall);
    }

    [Fact]
    public async Task Unsupported_model_is_refused_with_422_and_leaves_the_active_revision_and_key_unchanged()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new FakeProviderHandler();
        var envKey = AiSettingsDefaults.Marker("env");
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler, AiSettingsDefaults.Config(envKey)));
        var actor = await world.SignInOperatorAsync(host);
        var tenant = await AiSettingsGateway.SeedTenantAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await AiSettingsDb.SnapshotAsync(world.Database);
        var candidate = AiSettingsDefaults.Marker("unsupported");

        var refused = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(baseline),
            "not-in-catalog",
            AiSettingsDefaults.NewLarge,
            candidate);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(refused).ShouldBe("/fields/small_model");
        AiSettingsHttp.ProblemReason(refused).ShouldBe("unsupported_model");
        handler.KeyChecks.ShouldBeEmpty();
        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);
        (await AiSettingsDb.ActiveSecretCountAsync(world.Database)).ShouldBe(0);
        var admitted = await AiSettingsGateway.InvokeAdmittedAsync(host, tenant, AiSettingsDefaults.BaselineSmall);
        admitted.Status.ShouldBe(HealingLlmStatuses.Ok);
        handler.GatewayCalls[^1].Key.ShouldBe(envKey);
    }

    [Fact]
    public async Task Admission_refuses_a_model_not_in_the_installed_catalog_without_sending_it_to_the_provider()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new FakeProviderHandler();
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler));
        var actor = await world.SignInOperatorAsync(host);
        var tenant = await AiSettingsGateway.SeedTenantAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);

        (await AiSettingsGateway.CheckAccessAsync(host, tenant)).ShouldBeNull();
        var reply = await AiSettingsGateway.InvokeAsync(host, tenant, "not-in-catalog");

        reply.Refusal.ShouldBe(AuthoringLlmRefusal.ModelNotSupported);
        handler.GatewayCalls.ShouldBeEmpty();
    }
}
