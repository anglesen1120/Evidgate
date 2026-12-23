using System.Net;
using Evidgate.Modules.Identity.Login.Settings;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>A published sign-in secret reaches no response, history, audit, outbox, log, trace, metric or table.</summary>
[Trait("Category", "Docker")]
public sealed partial class SignInSettingsSecretLeakTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task Synthetic_secret_markers_reach_no_response_log_trace_metric_or_table()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        using var telemetry = new TelemetryCapture();
        var logs = new CapturingLoggerProvider();
        await using var rig = new SignInRig(world);
        using var host = rig.NewHost(logs: logs, deployed: false);
        var actor = await world.SignInOperatorAsync(host);
        var bodies = new List<string>();
        var secrets = new List<string>();

        foreach (var provider in SignInProvider.All)
        {
            var marker = await PublishMarkerAsync(actor, provider, rig, bodies);
            secrets.Add(marker);
            bodies.Add((await SettingsApi.ViewAsync(actor, provider.Group)).Body);
            bodies.Add((await SettingsApi.HistoryAsync(actor, provider.Group)).Body);
            await rig.EnrollAsync(host, provider);
            var login = await rig.LoginAsync(host, provider);
            login.Answer.Status.ShouldBe(HttpStatusCode.Found, login.Answer.Body);
            bodies.Add(login.Answer.Body);
            secrets.Add(await RefuseMarkerAsync(actor, provider, rig, bodies));
            secrets.Add(await RotateAsync(actor, provider, rig, bodies));
        }

        await SettingsDb.ExecuteAsync(
            world.Database,
            """
            update public.platform_secret_version
               set created_at = now() - interval '2 hours';
            update public.platform_secret_version
               set superseded_at = now() - interval '2 hours'
             where state = 'superseded';
            """);
        await SettingsRetire.RunAsync(world.Database);
        foreach (var provider in SignInProvider.All)
        {
            bodies.Add((await SettingsApi.ViewAsync(actor, provider.Group)).Body);
            bodies.Add((await SettingsApi.HistoryAsync(actor, provider.Group)).Body);
            var login = await rig.LoginAsync(host, provider);
            login.Answer.Status.ShouldBe(HttpStatusCode.Found, login.Answer.Body);
            bodies.Add(login.Answer.Body);
        }

        var texts = logs.Entries.SelectMany(entry => entry.Texts).Concat(telemetry.Texts).ToArray();
        foreach (var secret in secrets)
        {
            var sha = AiSettingsDefaults.Sha256Hex(secret);
            foreach (var value in new[] { secret, sha, sha.ToUpperInvariant() })
            {
                bodies.ShouldAllBe(body => !body.Contains(value, StringComparison.Ordinal));
                texts.ShouldAllBe(text => !text.Contains(value, StringComparison.OrdinalIgnoreCase));
                (await SettingsScan.ScanForMarkerAsync(world.Database, value)).ShouldBe(0);
            }

            var counts = await SettingsScan.SuperuserCountsAsync(
                world.Database,
                """
                select
                  (select count(*) from public.platform_operator_audit a where to_jsonb(a)::text ilike @pattern),
                  (select count(*) from public.outbox o where to_jsonb(o)::text ilike @pattern)
                """,
                ("@pattern", "%" + secret + "%"));
            counts.ShouldBe([0L, 0L]);
            await AiSettingsSecretLeakTests.AssertRawHashAbsentAsync(world.Database, sha);
        }
    }

    private static async Task<string> PublishMarkerAsync(
        SettingsActor actor, SignInProvider provider, SignInRig rig, List<string> bodies)
    {
        var marker = SignInProvider.NewSecret("leak-" + provider.Name);
        var clientId = provider.NewClientId("leak");
        rig.Endpoint.Accept(clientId, marker);
        var baseline = await SettingsApi.ViewAsync(actor, provider.Group);
        baseline.Status.ShouldBe(HttpStatusCode.OK);
        bodies.Add(baseline.Body);
        var published = await SettingsApi.PublishAsync(
            actor, baseline.ETag, SignInScenario.Json(clientId, marker), provider.Group);
        published.Status.ShouldBe(HttpStatusCode.OK, published.Body);
        bodies.Add(published.Body);
        return marker;
    }

    private static async Task<string> RefuseMarkerAsync(
        SettingsActor actor, SignInProvider provider, SignInRig rig, List<string> bodies)
    {
        var refusedSecret = SignInProvider.NewSecret("refused-" + provider.Name);
        rig.Endpoint.Accept(provider.NewClientId("other"), SignInProvider.NewSecret("other"));
        var view = await SettingsApi.ViewAsync(actor, provider.Group);
        var refused = await SettingsApi.PublishAsync(
            actor, view.ETag, SignInScenario.Json(provider.NewClientId("refused"), refusedSecret), provider.Group);
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        bodies.Add(refused.Body);
        return refusedSecret;
    }

    private static async Task<string> RotateAsync(
        SettingsActor actor, SignInProvider provider, SignInRig rig, List<string> bodies)
    {
        var next = SignInProvider.NewSecret("next-" + provider.Name);
        var nextId = provider.NewClientId("next");
        rig.Endpoint.Accept(nextId, next);
        var view = await SettingsApi.ViewAsync(actor, provider.Group);
        var rotated = await SettingsApi.PublishAsync(
            actor, view.ETag, SignInScenario.Json(nextId, next), provider.Group);
        rotated.Status.ShouldBe(HttpStatusCode.OK, rotated.Body);
        bodies.Add(rotated.Body);
        return next;
    }
}
