using System.Net;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>The composed AI view, daily-cap writes and the cap-raise refusal.</summary>
[Trait("Category", "Docker")]
public sealed partial class AiSettingsCapAndViewTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task Get_ai_returns_catalog_etags_switch_and_cap_raise_permission_false()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost(AiSettingsDefaults.HostConfig(new FakeProviderHandler()));
        var actor = await world.SignInOperatorAsync(host);
        var view = await AiSettingsHttp.ViewAiAsync(actor);

        view.Status.ShouldBe(HttpStatusCode.OK);
        view.ETag.ShouldBeNull();
        var json = view.Json;
        json.GetProperty("provider").GetProperty("kind").GetString().ShouldBe("anthropic");
        json.GetProperty("catalog").GetProperty("version").GetString().ShouldBe(AiSettingsDefaults.CatalogVersion);
        var models = json.GetProperty("catalog").GetProperty("models").EnumerateArray()
            .Select(model => model.GetProperty("id").GetString()).ToArray();
        models.ShouldBe(
        [
            AiSettingsDefaults.BaselineSmall,
            AiSettingsDefaults.BaselineLarge,
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
        ]);
        var settings = json.GetProperty("settings");
        settings.GetProperty("etag").GetString()!.ShouldStartWith("\"");
        settings.GetProperty("fields").GetProperty(AiSettingsContract.SmallModel).GetString()
            .ShouldBe(AiSettingsDefaults.BaselineSmall);
        settings.GetProperty("fields").GetProperty(AiSettingsContract.LargeModel).GetString()
            .ShouldBe(AiSettingsDefaults.BaselineLarge);
        settings.GetProperty("secrets").GetProperty(AiSettingsContract.ProviderKey)
            .GetProperty("configured").GetBoolean().ShouldBeTrue();
        var dailyCap = json.GetProperty("daily_cap");
        dailyCap.GetProperty("etag").GetString()!.ShouldStartWith("\"");
        dailyCap.GetProperty("daily_cap_micro").GetInt64().ShouldBe(AiSettingsDefaults.BaselineCapMicro);
        dailyCap.GetProperty("units").GetString().ShouldBe("micro_credit");
        var systemSwitch = json.GetProperty("system_switch");
        systemSwitch.GetProperty("etag").GetString().ShouldBe("\"0\"");
        systemSwitch.GetProperty("version").GetInt32().ShouldBe(0);
        systemSwitch.GetProperty("mode").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        var permissions = json.GetProperty("permissions");
        permissions.GetProperty("can_publish").GetBoolean().ShouldBeTrue();
        permissions.GetProperty("can_raise_cap").GetBoolean().ShouldBeFalse();
        permissions.GetProperty("can_set_switch").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Lowering_the_daily_cap_succeeds_and_below_todays_spend_is_allowed()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost(AiSettingsDefaults.HostConfig(new FakeProviderHandler()));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);

        var lowered = await AiSettingsHttp.PutCapAsync(
            actor, AiSettingsHttp.CapEtag(baseline), 700_000);
        lowered.Status.ShouldBe(HttpStatusCode.OK);
        lowered.Fields.GetProperty(AiSettingsContract.DailyCapMicro).GetInt64().ShouldBe(700_000);
        var afterLower = await AiSettingsHttp.ViewAiAsync(actor);
        afterLower.Json.GetProperty("daily_cap").GetProperty("daily_cap_micro").GetInt64().ShouldBe(700_000);
        await host.ExecuteOwnerSqlAsync(
            """
            insert into public.ai_spend_global (id, day, spent_micro)
            values (@id, (now() at time zone 'utc')::date, @spent)
            on conflict (day) do update set spent_micro = excluded.spent_micro
            """,
            ("id", Guid.CreateVersion7()), ("spent", 600_000L));

        var belowSpend = await AiSettingsHttp.PutCapAsync(
            actor, AiSettingsHttp.CapEtag(afterLower), 550_000);

        belowSpend.Status.ShouldBe(HttpStatusCode.OK);
        belowSpend.Fields.GetProperty(AiSettingsContract.DailyCapMicro).GetInt64().ShouldBe(550_000);
        var finalView = await AiSettingsHttp.ViewAiAsync(actor);
        finalView.Json.GetProperty("daily_cap").GetProperty("daily_cap_micro").GetInt64().ShouldBe(550_000);
    }

    [Fact]
    public async Task Raising_the_daily_cap_is_refused_with_403_billing_write_required_and_changes_nothing()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost(AiSettingsDefaults.HostConfig(new FakeProviderHandler()));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var lowered = await AiSettingsHttp.PutCapAsync(actor, AiSettingsHttp.CapEtag(baseline), 800_000);
        lowered.Status.ShouldBe(HttpStatusCode.OK);
        var current = await AiSettingsHttp.ViewAiAsync(actor);

        var before = await AiSettingsDb.SnapshotAsync(world.Database);
        var raised = await AiSettingsHttp.PutCapAsync(actor, AiSettingsHttp.CapEtag(current), 900_000);
        raised.Status.ShouldBe(HttpStatusCode.Forbidden);
        raised.ErrorCode.ShouldBe("billing_write_required");
        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);

        var spendView = await SettingsApi.ViewAsync(actor, AiSettingsContract.SpendGroup);
        spendView.Status.ShouldBe(HttpStatusCode.OK);
        var generic = await SettingsApi.SendOperatorAsync(
            actor,
            HttpMethod.Put,
            AiSettingsDefaults.SpendSettingsPath,
            """{"fields":{"daily_cap_micro":900000}}""",
            spendView.ETag);
        generic.Status.ShouldBe(HttpStatusCode.Forbidden);
        generic.ErrorCode.ShouldBe("billing_write_required");
        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);
    }

    [Fact]
    public async Task Cap_route_refuses_missing_etag_malformed_body_and_stale_etag()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost(AiSettingsDefaults.HostConfig(new FakeProviderHandler()));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await AiSettingsDb.SnapshotAsync(world.Database);

        var missing = await AiSettingsHttp.PutCapAsync(actor, null, 800_000);
        ((int)missing.Status).ShouldBe(428);
        var malformed = await AiSettingsHttp.PutCapJsonAsync(actor, AiSettingsHttp.CapEtag(baseline), "not-json");
        malformed.Status.ShouldBe(HttpStatusCode.BadRequest);
        var stale = await AiSettingsHttp.PutCapAsync(
            actor, "\"00000000-0000-0000-0000-000000000000\"", 800_000);
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);

        (await AiSettingsDb.SnapshotAsync(world.Database)).ShouldBe(before);
    }
}
