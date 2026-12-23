using System.Net;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using Microsoft.Extensions.Logging;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>The applied values and their source on the composed view, plus the spend and alert a cap write leaves alone.</summary>
public sealed partial class AiSettingsCapAndViewTests
{
    [Fact]
    public async Task Lowering_the_cap_keeps_todays_spend_and_alert_and_raising_writes_nothing()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost(AiSettingsDefaults.HostConfig(new FakeProviderHandler()));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await AiSettingsHttp.ViewAiAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        await host.ExecuteOwnerSqlAsync(
            """
            insert into public.ai_spend_global (id, day, spent_micro, alerted_at)
            values (@id, (now() at time zone 'utc')::date, @spent, now() - interval '1 hour')
            """,
            ("id", Guid.CreateVersion7()), ("spent", 600_000L));
        var spendBefore = await SpendRowAsync(world.Database);
        spendBefore.AlertedAt.ShouldNotBeNull();

        var lowered = await AiSettingsHttp.PutCapAsync(actor, AiSettingsHttp.CapEtag(baseline), 550_000);

        lowered.Status.ShouldBe(HttpStatusCode.OK, lowered.Body);
        (await SpendRowAsync(world.Database)).ShouldBe(spendBefore);
        var afterLower = await AiSettingsHttp.ViewAiAsync(actor);
        afterLower.Json.GetProperty("daily_cap").GetProperty("daily_cap_micro").GetInt64().ShouldBe(550_000);
        var state = await SettingsDb.StateAsync(world.Database, AiSettingsContract.SpendGroup);

        var raised = await AiSettingsHttp.PutCapAsync(actor, AiSettingsHttp.CapEtag(afterLower), 900_000);

        raised.Status.ShouldBe(HttpStatusCode.Forbidden);
        raised.ErrorCode.ShouldBe("billing_write_required");
        (await SettingsDb.StateAsync(world.Database, AiSettingsContract.SpendGroup)).ShouldBe(state);
        (await SpendRowAsync(world.Database)).ShouldBe(spendBefore);
    }

    [Fact]
    public async Task Applied_ai_models_and_cap_show_deployment_values_until_a_publish_then_the_revision()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var noneHost = world.NewHost(AiSettingsDefaults.HostConfig(
            new FakeProviderHandler(),
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["EVIDGATE:Healing:Llm:Provider"] = "none" }));
        var dueHost = world.NewHost(AiSettingsDefaults.HostConfig(
            new FakeProviderHandler(), AiSettingsDefaults.Config(AiSettingsDefaults.Marker("env"))));
        var noneActor = await world.SignInOperatorAsync(noneHost);
        var dueActor = await world.SignInOperatorAsync(dueHost);
        var first = await AiSettingsHttp.ViewAiAsync(noneActor);
        first.Status.ShouldBe(HttpStatusCode.OK);
        first.Json.GetProperty("settings").GetProperty("fields").GetProperty(AiSettingsContract.SmallModel).GetString()
            .ShouldBe(string.Empty);
        first.Json.GetProperty("daily_cap").GetProperty("daily_cap_micro").ValueKind
            .ShouldBe(System.Text.Json.JsonValueKind.Null);

        var changed = await AiSettingsHttp.ViewAiAsync(dueActor);

        changed.Status.ShouldBe(HttpStatusCode.OK, changed.Body);
        changed.Json.GetProperty("settings").GetProperty("fields").GetProperty(AiSettingsContract.SmallModel).GetString()
            .ShouldBe(string.Empty, "the stored blank stays stored");
        var changedSettings = changed.Json.GetProperty("settings");
        AssertApplied(changedSettings, AiSettingsContract.SmallModel, AiSettingsDefaults.BaselineSmall, "deployment");
        AssertApplied(changedSettings, AiSettingsContract.LargeModel, AiSettingsDefaults.BaselineLarge, "deployment");
        changed.Json.GetProperty("daily_cap").GetProperty("daily_cap_micro").GetInt64()
            .ShouldBe(AiSettingsDefaults.BaselineCapMicro);
        changed.Json.GetProperty("daily_cap").GetProperty("source").GetString().ShouldBe("deployment");
        changed.Json.GetProperty("settings").GetProperty("secrets").GetProperty(AiSettingsContract.ProviderKey)
            .GetProperty("configured").GetBoolean().ShouldBeTrue();
        changed.Json.GetProperty("settings").GetProperty("secrets").GetProperty(AiSettingsContract.ProviderKey)
            .GetProperty("rotated_at").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        changed.Json.GetProperty("permissions").GetProperty("can_enable").GetBoolean().ShouldBeFalse();

        var published = await AiSettingsHttp.PublishAiAsync(
            dueActor,
            AiSettingsHttp.SettingsEtag(changed),
            AiSettingsDefaults.NewSmall,
            AiSettingsDefaults.NewLarge,
            AiSettingsDefaults.Marker("applied"));

        published.Status.ShouldBe(HttpStatusCode.OK, published.Body);
        AssertApplied(published.Json, AiSettingsContract.SmallModel, AiSettingsDefaults.NewSmall, "revision");
        AssertApplied(published.Json, AiSettingsContract.LargeModel, AiSettingsDefaults.NewLarge, "revision");
        var capped = await AiSettingsHttp.PutCapAsync(
            dueActor, AiSettingsHttp.CapEtag(await AiSettingsHttp.ViewAiAsync(dueActor)), 700_000);
        capped.Status.ShouldBe(HttpStatusCode.OK, capped.Body);
        var final = await AiSettingsHttp.ViewAiAsync(noneActor);
        var finalSettings = final.Json.GetProperty("settings");
        AssertApplied(finalSettings, AiSettingsContract.SmallModel, AiSettingsDefaults.NewSmall, "revision");
        AssertApplied(finalSettings, AiSettingsContract.LargeModel, AiSettingsDefaults.NewLarge, "revision");
        final.Json.GetProperty("daily_cap").GetProperty("daily_cap_micro").GetInt64().ShouldBe(700_000);
        final.Json.GetProperty("daily_cap").GetProperty("source").GetString().ShouldBe("revision");
    }

    [Fact]
    public async Task Permissions_can_enable_follows_the_deployment_apply_setting()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var on = new Dictionary<string, string?>(AiSettingsDefaults.Config(AiSettingsDefaults.Marker("env")), StringComparer.Ordinal)
        {
            ["EVIDGATE:Healing:Apply"] = "true",
        };
        var offHost = world.NewHost(AiSettingsDefaults.HostConfig(new FakeProviderHandler()));
        var onHost = world.NewHost(AiSettingsDefaults.HostConfig(new FakeProviderHandler(), on));

        var off = await AiSettingsHttp.ViewAiAsync(await world.SignInOperatorAsync(offHost));
        var enabled = await AiSettingsHttp.ViewAiAsync(await world.SignInOperatorAsync(onHost));

        off.Json.GetProperty("permissions").GetProperty("can_enable").GetBoolean().ShouldBeFalse();
        enabled.Json.GetProperty("permissions").GetProperty("can_enable").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task No_drift_warning_for_a_blank_model_or_unbounded_cap_while_a_real_change_still_warns()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var noneHost = world.NewHost(AiSettingsDefaults.HostConfig(
            new FakeProviderHandler(),
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["EVIDGATE:Healing:Llm:Provider"] = "none" }));
        var firstActor = await world.SignInOperatorAsync(noneHost);
        (await AiSettingsHttp.ViewAiAsync(firstActor)).Status.ShouldBe(HttpStatusCode.OK);
        (await SettingsApi.ViewAsync(firstActor)).Status.ShouldBe(HttpStatusCode.OK);
        var logs = new CapturingLoggerProvider();
        var dueHost = world.NewHost(new SettingsHostConfig
        {
            Logs = logs,
            Listen = false,
            PollInterval = TimeSpan.FromHours(1),
            Extra = new Dictionary<string, string?>(
                AiSettingsDefaults.Config(AiSettingsDefaults.Marker("env")), StringComparer.Ordinal)
            {
                [PlatformSettingsGroups.LimitKey] = "222",
            },
        });
        _ = dueHost.Services;

        bool Warns(string key) => logs.Entries.Any(entry =>
            entry.Category.EndsWith("PlatformSettingsReader", StringComparison.Ordinal)
            && entry.Level == LogLevel.Warning
            && entry.Message.Contains(key, StringComparison.Ordinal));

        (await SettingsDb.WaitUntilAsync(() => Warns(PlatformSettingsGroups.LimitKey), TimeSpan.FromSeconds(15)))
            .ShouldBeTrue("the really ignored key must still warn at startup");
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Warns("EVIDGATE:Authoring:Generation:Routing:SmallModel").ShouldBeFalse();
        Warns("EVIDGATE:Authoring:Generation:Routing:LargeModel").ShouldBeFalse();
        Warns("EVIDGATE:Healing:Llm:GlobalDailyCapMicro").ShouldBeFalse();
    }

    private static void AssertApplied(System.Text.Json.JsonElement settings, string field, string value, string source)
    {
        var applied = settings.GetProperty("applied").GetProperty(field);
        applied.GetProperty("value").GetString().ShouldBe(value);
        applied.GetProperty("source").GetString().ShouldBe(source);
    }

    private static async Task<SpendRow> SpendRowAsync(DatabaseFixture database)
    {
        await using var connection = await SettingsDb.OwnerConnectionAsync(database);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            select spent_micro, alerted_at, version from public.ai_spend_global
             where day = (now() at time zone 'utc')::date
            """;
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        (await reader.ReadAsync(TestContext.Current.CancellationToken)).ShouldBeTrue("the synthetic spend row must exist");
        return new SpendRow(
            reader.GetInt64(0),
            await reader.IsDBNullAsync(1, TestContext.Current.CancellationToken) ? (DateTime?)null : reader.GetDateTime(1),
            reader.GetInt32(2));
    }

    private sealed record SpendRow(long SpentMicro, DateTime? AlertedAt, int Version);
}
