using System.Net;
using Evidgate.Modules.Identity.Login.Settings;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>A sign-in secret refused by a stale tag or a timed-out check reaches no response, log, trace or table.</summary>
public sealed partial class SignInSettingsSecretLeakTests
{
    [Fact]
    public async Task Conflict_and_timeout_secret_markers_reach_no_response_log_trace_or_table()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        using var telemetry = new TelemetryCapture();
        var logs = new CapturingLoggerProvider();
        await using var rig = new SignInRig(world);
        using var host = rig.NewHost(logs: logs, extra: Timeouts());
        var actor = await world.SignInOperatorAsync(host);
        var bodies = new List<string>();
        var secrets = new List<string>();

        foreach (var provider in SignInProvider.All)
        {
            await PublishAndRefuseAsync(actor, provider, rig, bodies, secrets);
        }

        var texts = logs.Entries.SelectMany(entry => entry.Texts).Concat(telemetry.Texts).ToArray();
        foreach (var secret in secrets)
        {
            await AssertAbsentAsync(world.Database, bodies, texts, secret);
        }
    }

    private static Dictionary<string, string?> Timeouts() => new(StringComparer.Ordinal)
    {
        [SignInProvider.Google.HttpTimeoutConfigKey] = "1",
        [SignInProvider.Entra.HttpTimeoutConfigKey] = "1",
    };

    private static async Task PublishAndRefuseAsync(
        SettingsActor actor,
        SignInProvider provider,
        SignInRig rig,
        List<string> bodies,
        List<string> secrets)
    {
        var baseline = await SettingsApi.ViewAsync(actor, provider.Group);
        baseline.Status.ShouldBe(HttpStatusCode.OK, baseline.Body);
        bodies.Add(baseline.Body);
        var firstId = provider.NewClientId("leak-first");
        var firstSecret = SignInProvider.NewSecret("leak-first-" + provider.Name);
        rig.Endpoint.Accept(firstId, firstSecret);
        var first = await SettingsApi.PublishAsync(
            actor, baseline.ETag, SignInScenario.Json(firstId, firstSecret), provider.Group);
        first.Status.ShouldBe(HttpStatusCode.OK, first.Body);
        bodies.Add(first.Body);
        secrets.Add(firstSecret);

        var conflictId = provider.NewClientId("conflict");
        var conflictSecret = SignInProvider.NewSecret("conflict-" + provider.Name);
        rig.Endpoint.Accept(conflictId, conflictSecret);
        var conflict = await SettingsApi.PublishAsync(
            actor, baseline.ETag, SignInScenario.Json(conflictId, conflictSecret), provider.Group);
        conflict.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        bodies.Add(conflict.Body);
        secrets.Add(conflictSecret);

        var slowId = provider.NewClientId("slow");
        var slowSecret = SignInProvider.NewSecret("slow-" + provider.Name);
        rig.Endpoint.Accept(slowId, slowSecret);
        rig.Endpoint.Override = async (call, cancellationToken) =>
        {
            if (call.ClientId == slowId && call.Secret == slowSecret)
            {
                await Task.Delay(TimeSpan.FromMinutes(5), cancellationToken);
            }

            return null;
        };
        var current = await SettingsApi.ViewAsync(actor, provider.Group);
        var timedOut = await SettingsApi.PublishAsync(
            actor, current.ETag, SignInScenario.Json(slowId, slowSecret), provider.Group);
        timedOut.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        timedOut.ErrorCode.ShouldBe("settings_check_failed");
        bodies.Add(timedOut.Body);
        secrets.Add(slowSecret);
        bodies.Add((await SettingsApi.ViewAsync(actor, provider.Group)).Body);
        bodies.Add((await SettingsApi.HistoryAsync(actor, provider.Group)).Body);
    }

    private static async Task AssertAbsentAsync(
        DatabaseFixture database, List<string> bodies, string[] texts, string secret)
    {
        var sha = AiSettingsDefaults.Sha256Hex(secret);
        foreach (var value in new[] { secret, sha, sha.ToUpperInvariant() })
        {
            bodies.ShouldAllBe(body => !body.Contains(value, StringComparison.Ordinal));
            texts.ShouldAllBe(text => !text.Contains(value, StringComparison.OrdinalIgnoreCase));
            (await SettingsScan.ScanForMarkerAsync(database, value)).ShouldBe(0);
        }

        await AiSettingsSecretLeakTests.AssertRawHashAbsentAsync(database, sha);
        var counts = await SettingsScan.SuperuserCountsAsync(
            database,
            """
            select
              (select count(*) from public.platform_operator_audit a where to_jsonb(a)::text ilike @pattern),
              (select count(*) from public.outbox o where to_jsonb(o)::text ilike @pattern)
            """,
            ("@pattern", "%" + secret + "%"));
        counts.ShouldBe([0L, 0L]);
    }
}
