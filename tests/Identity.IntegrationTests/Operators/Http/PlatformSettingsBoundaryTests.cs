using System.Net;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// Boundary and refusal checks the acceptance suites did not name: history cursor/limit bounds, no echoed
/// secret in a refusal body, and a failed secret rotation that leaves both hosts on the old active version.
/// </summary>
[Trait("Category", "Docker")]
public sealed class PlatformSettingsBoundaryTests(DatabaseFixture fixture)
{
    private const string Group = PlatformSettingsGroups.Default;
    private const string Slot = PlatformSettingsGroups.SecretSlot;

    private static string Marker(string label) =>
        "evidgate-boundary-secret-" + label + "-" + Guid.CreateVersion7().ToString("N");

    private static string SecretPublishJson(string marker, int limit = 30) =>
        SettingsApi.PublishJson(
            limit,
            secrets: new Dictionary<string, string>(StringComparer.Ordinal) { [Slot] = marker });

    [Fact]
    public async Task History_rejects_malformed_cursor_and_out_of_range_limit_without_reading()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost();
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        var before = await SettingsDb.StateAsync(world.Database);

        var malformed = await SettingsApi.HistoryAsync(actor, cursor: "not-a-cursor");
        malformed.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        malformed.ErrorCode.ShouldBe("request_invalid");
        malformed.Json.GetProperty("error").GetProperty("details")[0].GetProperty("path").GetString()
            .ShouldBe("cursor");

        foreach (var query in new[] { "limit=0", "limit=201", "limit=abc" })
        {
            var refused = await SettingsApi.SendOperatorAsync(
                actor, HttpMethod.Get, SettingsApi.ViewPath() + "/history?" + query);
            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, query);
            refused.ErrorCode.ShouldBe("request_invalid", query);
            refused.Json.GetProperty("error").GetProperty("details")[0].GetProperty("path").GetString()
                .ShouldBe("limit", query);
        }

        var unknown = await SettingsApi.HistoryAsync(actor, "no.such.group", cursor: "not-a-cursor");
        unknown.Status.ShouldBe(HttpStatusCode.NotFound);
        unknown.ErrorCode.ShouldBe("not_found");

        var max = await SettingsApi.HistoryAsync(actor, limit: 200);
        max.Status.ShouldBe(HttpStatusCode.OK);
        max.Json.GetProperty("items").GetArrayLength().ShouldBe(1);
        max.Json.GetProperty("next_cursor").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);

        var defaultPage = await SettingsApi.HistoryAsync(actor);
        defaultPage.Status.ShouldBe(HttpStatusCode.OK);
        defaultPage.Json.GetProperty("items").GetArrayLength().ShouldBe(1);

        (await SettingsDb.StateAsync(world.Database)).ShouldBe(before);
    }

    [Fact]
    public async Task Refused_publish_responses_never_echo_a_submitted_secret()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var host = world.NewHost();
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await SettingsApi.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);

        var first = Marker("active");
        var published = await SettingsApi.PublishAsync(actor, baseline.ETag, SecretPublishJson(first));
        published.Status.ShouldBe(HttpStatusCode.OK);
        var before = await SettingsDb.StateAsync(world.Database);

        var staleMarker = Marker("stale");
        var stale = await SettingsApi.PublishAsync(actor, baseline.ETag, SecretPublishJson(staleMarker, 31));
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        stale.ErrorCode.ShouldBe("precondition_failed");
        stale.Body.ShouldNotContain(staleMarker);
        stale.Body.ShouldNotContain(first);
        (await SettingsDb.StateAsync(world.Database)).ShouldBe(before);

        var tooLong = new string('z', 257);
        var invalid = await SettingsApi.PublishAsync(actor, published.ETag, SecretPublishJson(tooLong, 31));
        invalid.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        invalid.ErrorCode.ShouldBe("request_invalid");
        invalid.Body.ShouldNotContain(tooLong);
        invalid.Body.ShouldNotContain(first);
        (await SettingsDb.StateAsync(world.Database)).ShouldBe(before);

        (await SettingsConsumer.ReadFreshSecretAsync(host)).ShouldBe(first);
    }

    [Fact]
    public async Task Failed_secret_rotation_rolls_back_and_keeps_the_old_active_version_on_both_hosts()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var hostA = world.NewHost();
        var hostB = world.NewHost(new SettingsHostConfig
        {
            Listen = false,
            PollInterval = TimeSpan.FromHours(1),
        });
        _ = hostB.Services;
        var actor = await world.SignInOperatorAsync(hostA);
        var baseline = await SettingsApi.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK);

        var first = Marker("first");
        var published = await SettingsApi.PublishAsync(actor, baseline.ETag, SecretPublishJson(first));
        published.Status.ShouldBe(HttpStatusCode.OK);
        (await SettingsConsumer.ReadFreshSecretAsync(hostA)).ShouldBe(first);
        (await SettingsConsumer.ReadFreshSecretAsync(hostB)).ShouldBe(first);
        var activeBefore = await ActiveVersionAsync(world.Database);
        var before = await SettingsDb.StateAsync(world.Database);

        var second = Marker("second");
        try
        {
            await SettingsFaults.InjectNoticeFailureAsync(hostA);
            var failed = await SettingsApi.PublishAsync(actor, published.ETag, SecretPublishJson(second, 31));
            ((int)failed.Status).ShouldBeGreaterThanOrEqualTo(500);
            failed.Body.ShouldNotContain(second);
        }
        finally
        {
            await SettingsFaults.RemoveAsync(hostA);
        }

        var after = await SettingsDb.StateAsync(world.Database);
        after.Revisions.ShouldBe(before.Revisions);
        after.CurrentRevision.ShouldBe(before.CurrentRevision);
        after.Notices.ShouldBe(before.Notices);
        (await SettingsDb.AuditCountAsync(world.Database, Group, "platform_setting.publish")).ShouldBe(1);
        (await ActiveVersionAsync(world.Database)).ShouldBe(activeBefore);
        (await SettingsConsumer.ReadFreshSecretAsync(hostA)).ShouldBe(first);
        (await SettingsConsumer.ReadFreshSecretAsync(hostB)).ShouldBe(first);

        var third = Marker("third");
        var retried = await SettingsApi.PublishAsync(actor, published.ETag, SecretPublishJson(third, 31));
        retried.Status.ShouldBe(HttpStatusCode.OK);
        (await SettingsConsumer.ReadFreshSecretAsync(hostA)).ShouldBe(third);
        (await SettingsConsumer.ReadFreshSecretAsync(hostB)).ShouldBe(third);
    }

    private static Task<Guid> ActiveVersionAsync(DatabaseFixture database) =>
        SettingsDb.ScalarAsync<Guid>(
            database,
            "select id from public.platform_secret_version where group_name = @group and slot = @slot and state = 'active'",
            ("group", Group), ("slot", Slot));
}
