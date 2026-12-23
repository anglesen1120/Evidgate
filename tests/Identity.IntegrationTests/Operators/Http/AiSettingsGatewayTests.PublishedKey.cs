using System.Net;
using System.Text.Json;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>The published model pair and key shape the gateway, a refused key leaves them in place, and a stale one stores nothing.</summary>
public sealed partial class AiSettingsGatewayTests
{
    [Fact]
    public async Task Published_pair_in_the_request_shape_drives_the_gateway_and_a_wrong_key_leaves_it_in_place()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new FakeProviderHandler();
        var firstKey = AiSettingsDefaults.Marker("good");
        var wrongKey = AiSettingsDefaults.Marker("wrong");
        handler.Responder = (call, _, _) => Task.FromResult(
            call.IsKeyCheck && call.Key == wrongKey
                ? FakeProviderHandler.Json(HttpStatusCode.Unauthorized, """{"error":"invalid"}""")
                : FakeProviderHandler.DefaultResponse(call));
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler, AiSettingsDefaults.Config(AiSettingsDefaults.Marker("env"))));
        var actor = await world.SignInOperatorAsync(host);
        var tenant = await AiSettingsGateway.SeedTenantAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);

        using (var shape = JsonDocument.Parse(AiSettingsHttp.PublishJson(AiSettingsDefaults.NewSmall, AiSettingsDefaults.NewLarge, firstKey)))
        {
            shape.RootElement.EnumerateObject().Select(member => member.Name).ShouldBe(["fields", "secrets"]);
            shape.RootElement.GetProperty("fields").EnumerateObject().Select(member => member.Name)
                .ShouldBe([AiSettingsContract.SmallModel, AiSettingsContract.LargeModel]);
            shape.RootElement.GetProperty("secrets").EnumerateObject().Select(member => member.Name)
                .ShouldBe([AiSettingsContract.ProviderKey]);
        }

        var published = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(baseline),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            firstKey);
        published.Status.ShouldBe(HttpStatusCode.OK, published.Body);
        (await AiSettingsGateway.InvokeAdmittedAsync(host, tenant, AiSettingsDefaults.NewSmall))
            .Status.ShouldBe(HealingLlmStatuses.Ok);
        handler.GatewayCalls[^1].Key.ShouldBe(firstKey);
        handler.GatewayCalls[^1].Model.ShouldBe(AiSettingsDefaults.NewSmall);

        var before = await AiSettingsDb.SnapshotAsync(world.Database);
        var current = await AiSettingsHttp.ViewAiAsync(actor);
        current.Status.ShouldBe(HttpStatusCode.OK, current.Body);
        var wrong = await AiSettingsHttp.PublishAiAsync(
            actor,
            AiSettingsHttp.SettingsEtag(current),
            AiSettingsDefaults.BaselineSmall,
            AiSettingsDefaults.BaselineLarge,
            wrongKey);
        wrong.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        wrong.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(wrong).ShouldBe("/secrets/provider_key");
        AiSettingsHttp.ProblemReason(wrong).ShouldBe("not_verified");
        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);

        (await AiSettingsGateway.InvokeAdmittedAsync(host, tenant, AiSettingsDefaults.NewLarge))
            .Status.ShouldBe(HealingLlmStatuses.Ok);
        handler.GatewayCalls[^1].Key.ShouldBe(firstKey);
        handler.GatewayCalls[^1].Model.ShouldBe(AiSettingsDefaults.NewLarge);
        handler.GatewayCalls.ShouldNotContain(call => call.Key == wrongKey);
        (await SettingsConsumer.ReadFreshSecretAsync(host, AiSettingsContract.ProviderKey, AiSettingsContract.Group))
            .ShouldBe(firstKey);
    }

    [Fact]
    public async Task A_second_operator_publishing_from_the_same_etag_gets_412_and_stores_nothing()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var handler = new FakeProviderHandler();
        var host = world.NewHost(AiSettingsDefaults.HostConfig(handler));
        var first = await world.SignInOperatorAsync(host);
        var second = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(first);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var etag = AiSettingsHttp.SettingsEtag(baseline);
        var winnerKey = AiSettingsDefaults.Marker("winner");
        var winner = await AiSettingsHttp.PublishAiAsync(
            first, etag, AiSettingsDefaults.NewSmall, AiSettingsDefaults.NewLarge, winnerKey);
        winner.Status.ShouldBe(HttpStatusCode.OK, winner.Body);
        var before = await AiSettingsDb.SnapshotAsync(world.Database);
        var loserKey = AiSettingsDefaults.Marker("loser");

        var loser = await AiSettingsHttp.PublishAiAsync(
            second, etag, AiSettingsDefaults.BaselineSmall, AiSettingsDefaults.BaselineLarge, loserKey);

        loser.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        loser.ErrorCode.ShouldBe("precondition_failed");
        handler.KeyChecks.ShouldNotContain(call => call.Key == loserKey);
        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);
        (await SettingsConsumer.ReadFreshSecretAsync(host, AiSettingsContract.ProviderKey, AiSettingsContract.Group))
            .ShouldBe(winnerKey);
    }
}
