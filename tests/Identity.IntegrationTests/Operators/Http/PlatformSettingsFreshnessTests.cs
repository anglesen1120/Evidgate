using System.Net;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Acceptance 7: the token-lifetime consumer enforces the new value at once and never uses a stale one.</summary>
[Trait("Category", "Docker")]
public sealed class PlatformSettingsFreshnessTests(DatabaseFixture fixture)
{
    private const string TokenGroup = "identity.api_token";
    private const string MaxLifetime = "max_lifetime_days";

    private static string TokenPublishJson(int days) =>
        SettingsApi.PublishJson($$"""{"{{MaxLifetime}}":{{days.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}""");

    [Fact]
    public async Task Lowering_the_max_lifetime_on_host_A_makes_host_B_refuse_a_longer_token_and_accept_a_shorter_one()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var limits = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:ApiToken:MaxLifetimeDays"] = "30",
        };
        var hostA = world.NewHost(new SettingsHostConfig { Extra = limits });
        var hostB = world.NewHost(new SettingsHostConfig
        {
            Extra = limits,
            TenantSurface = true,
            Listen = false,
            PollInterval = TimeSpan.FromHours(1),
        });
        _ = hostB.Services;
        var actor = await world.SignInOperatorAsync(hostA);
        var baseline = await SettingsApi.ViewAsync(actor, TokenGroup);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        baseline.Fields.GetProperty(MaxLifetime).GetInt32().ShouldBe(30);

        var (tenantClient, admin) = await world.SignInTenantAsync(hostB);
        var token = TestContext.Current.CancellationToken;
        var settingsB = SettingsConsumer.Of(hostB);
        var warm = await settingsB.CurrentAsync(TokenGroup, token);
        warm!.Sequence.ShouldBe(1);
        warm.GetInt32(MaxLifetime).ShouldBe(30);

        var existingExpiry = hostB.Clock.GetUtcNow().AddDays(25);
        var existing = await SettingsApi.CreateApiTokenAsync(tenantClient, admin, existingExpiry, "existing-token");
        existing.Status.ShouldBe(HttpStatusCode.OK);
        var existingPrefix = existing.Json.GetProperty("prefix").GetString()!;

        var lowered = await SettingsApi.PublishAsync(actor, baseline.ETag, TokenPublishJson(10), TokenGroup);
        lowered.Status.ShouldBe(HttpStatusCode.OK);
        (await settingsB.CurrentAsync(TokenGroup, token))!.Sequence.ShouldBe(1);

        var refused = await SettingsApi.CreateApiTokenAsync(
            tenantClient, admin, hostB.Clock.GetUtcNow().AddDays(20), "too-long");
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("schema_invalid");
        (await SettingsDb.ApiTokenCountAsync(world.Database, admin.ProjectId)).ShouldBe(1);
        var storedExpiry = await SettingsDb.ApiTokenExpiryAsync(world.Database, existingPrefix);
        Math.Abs((storedExpiry!.Value - existingExpiry).TotalMilliseconds).ShouldBeLessThan(1);

        var accepted = await SettingsApi.CreateApiTokenAsync(
            tenantClient, admin, hostB.Clock.GetUtcNow().AddDays(5), "short-token");
        accepted.Status.ShouldBe(HttpStatusCode.OK);
        (await SettingsDb.ApiTokenCountAsync(world.Database, admin.ProjectId)).ShouldBe(2);
    }

    [Fact]
    public async Task Token_creation_is_refused_when_the_lifetime_pointer_cannot_be_read_and_recovers_when_it_can()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost(new SettingsHostConfig { TenantSurface = true });
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor, TokenGroup);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var (tenantClient, admin) = await world.SignInTenantAsync(host);
        var now = host.Clock.GetUtcNow();
        var first = await SettingsApi.CreateApiTokenAsync(tenantClient, admin, now.AddDays(5), "before-revoke");
        first.Status.ShouldBe(HttpStatusCode.OK);

        await host.ExecuteSuperuserSqlAsync(
            "revoke execute on function evidgate.platform_setting_effective(text) from evidgate_app");
        try
        {
            var refused = await SettingsApi.CreateApiTokenAsync(tenantClient, admin, now.AddDays(1), "while-unreadable");
            refused.Status.ShouldBe(HttpStatusCode.ServiceUnavailable);
            refused.ErrorCode.ShouldBe("unavailable");
            (await SettingsDb.ApiTokenCountAsync(world.Database, admin.ProjectId)).ShouldBe(1);
        }
        finally
        {
            await host.ExecuteSuperuserSqlAsync(
                "grant execute on function evidgate.platform_setting_effective(text) to evidgate_app");
        }

        var recovered = await SettingsApi.CreateApiTokenAsync(tenantClient, admin, now.AddDays(1), "after-grant");
        recovered.Status.ShouldBe(HttpStatusCode.OK);
        (await SettingsDb.ApiTokenCountAsync(world.Database, admin.ProjectId)).ShouldBe(2);
    }

    [Fact]
    public async Task A_late_read_of_an_older_pointer_never_moves_the_consumer_back()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost();
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var published = await SettingsApi.PublishAsync(actor, baseline.ETag, SettingsApi.PublishJson(31));
        published.Status.ShouldBe(HttpStatusCode.OK);
        var settings = SettingsConsumer.Of(host);
        var token = TestContext.Current.CancellationToken;
        (await settings.RequireFreshAsync(PlatformSettingsGroups.Default, token))!.Sequence.ShouldBe(2);

        await host.ExecuteSuperuserSqlAsync(
            "update public.platform_setting_current set revision_id = @old where group_name = @group",
            ("old", baseline.RevisionId), ("group", PlatformSettingsGroups.Default));
        await host.ExecuteSuperuserSqlAsync(
            "insert into public.platform_setting_notice (group_name, revision_id) values (@group, @old)",
            ("old", baseline.RevisionId), ("group", PlatformSettingsGroups.Default));

        var stale = await settings.RequireFreshAsync(PlatformSettingsGroups.Default, token);
        stale!.Sequence.ShouldBe(2);
        stale.RevisionId.ShouldBe(published.RevisionId);
        stale.GetInt32(PlatformSettingsGroups.Limit).ShouldBe(31);
        (await settings.CurrentAsync(PlatformSettingsGroups.Default, token))!.Sequence.ShouldBe(2);
    }
}
