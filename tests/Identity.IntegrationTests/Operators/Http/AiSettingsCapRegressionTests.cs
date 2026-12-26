using System.Net;
using System.Text.Json;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>An unconfigured first read stores no cap or models; a later configured host supplies them.</summary>
[Trait("Category", "Docker")]
public sealed class AiSettingsCapRegressionTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task Provider_none_view_without_configured_cap_reports_null_and_later_http_cap_drives_reservations()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var noneExtra = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Healing:Llm:Provider"] = "none",
        };
        var noneHost = world.NewHost(AiSettingsDefaults.HostConfig(new FakeProviderHandler(), noneExtra));
        var noneActor = await world.SignInOperatorAsync(noneHost);
        var noneView = await AiSettingsHttp.ViewAiAsync(noneActor);

        noneView.Status.ShouldBe(HttpStatusCode.OK);
        noneView.Json.GetProperty("daily_cap").GetProperty("daily_cap_micro").ValueKind.ShouldBe(JsonValueKind.Null);
        noneView.Json.GetProperty("settings").GetProperty("fields").GetProperty("small_model").GetString()
            .ShouldBe(string.Empty);

        var envKey = AiSettingsDefaults.Marker("cap-env");
        var probe = MessagesApiFixtures.PricedAt(
            ("small-one", 1_000_000), ("large-one", 2_000_000), ("small-two", 1_500_000), ("large-two", 3_000_000));
        var highHandler = new FakeProviderHandler();
        var highConfig = AiSettingsDefaults.Config(envKey);
        highConfig["EVIDGATE:Authoring:Generation:Routing:Catalog"] = probe;
        highConfig["EVIDGATE:Healing:Llm:GlobalDailyCapMicro"] = "5000000";
        var highHost = world.NewHost(AiSettingsDefaults.HostConfig(highHandler, highConfig));
        var lowConfig = new Dictionary<string, string?>(highConfig, StringComparer.Ordinal)
        {
            ["EVIDGATE:Healing:Llm:GlobalDailyCapMicro"] = "1500000",
        };
        var lowHandler = new FakeProviderHandler();
        var lowHost = world.NewHost(AiSettingsDefaults.HostConfig(lowHandler, lowConfig));
        var actor = await world.SignInOperatorAsync(highHost);
        var tenant = await AiSettingsGateway.SeedTenantAsync(highHost);
        var view = await AiSettingsHttp.ViewAiAsync(actor);

        view.Status.ShouldBe(HttpStatusCode.OK);
        view.Json.GetProperty("daily_cap").GetProperty("daily_cap_micro").GetInt64().ShouldBe(5_000_000);
        view.Json.GetProperty("catalog").GetProperty("version").GetString().ShouldBe(
            AiSettingsDefaults.CatalogVersion);
        view.Json.GetProperty("catalog").GetProperty("models").EnumerateArray().Select(m => m.GetProperty("id").GetString())
            .ShouldContain(AiSettingsDefaults.BaselineSmall);

        var above = await AiSettingsGateway.InvokeAsync(lowHost, tenant, AiSettingsDefaults.BaselineSmall);
        above.Refusal.ShouldBe(AuthoringLlmRefusal.SpendCapReached);
        lowHandler.GatewayCalls.ShouldBeEmpty();
        var below = await AiSettingsGateway.InvokeAdmittedAsync(highHost, tenant, AiSettingsDefaults.BaselineSmall);
        below.Status.ShouldBe(HealingLlmStatuses.Ok);
        highHandler.GatewayCalls[^1].Key.ShouldBe(envKey);
        highHandler.GatewayCalls[^1].Model.ShouldBe(AiSettingsDefaults.BaselineSmall);
    }
}
