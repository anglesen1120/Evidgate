using System.Net;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// QA leak sweep over the mail diagnostic surface: the key marker, the configured recipient marker and a provider
/// error body marker must reach no response, history, audit row, log line, trace tag or metric label.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MailSettingsLeakTelemetryTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task Marker_in_key_recipient_and_provider_body_reaches_no_response_history_audit_log_trace_or_metric()
    {
        using var telemetry = new TelemetryCapture();
        await using var world = await MailDiagnosticWorld.CreateAsync(fixture);
        var providerMarker = "evidgate-synthetic-provider-body-" + Guid.CreateVersion7().ToString("N");
        var responses = new List<string>();

        var view = await MailSettings.ViewAsync(world.Operator);
        view.Status.ShouldBe(HttpStatusCode.OK, view.Body);
        responses.Add(view.Body);
        var history = await MailSettings.HistoryAsync(world.Operator);
        history.Status.ShouldBe(HttpStatusCode.OK, history.Body);
        responses.Add(history.Body);

        world.Provider.EmailResponse = _ => DiagnosticProvider.Json(
            HttpStatusCode.UnprocessableEntity,
            "{\"name\":\"validation_error\",\"message\":\"boom "
            + providerMarker
            + " "
            + world.Marker
            + "\"}");
        var request = await world.RequestAsync();
        var id = MailDiagnosticWorld.AcceptedId(request);
        responses.Add(request.Body);
        await world.DispatchAsync(id);
        var read = await world.GetAsync(id);
        read.Status.ShouldBe(HttpStatusCode.OK, read.Body);
        read.Json.GetProperty("failure_code").GetString().ShouldBe("provider_rejected_422");
        responses.Add(read.Body);

        var logs = world.Logs.Entries;
        logs.ShouldNotBeEmpty("the host logs were captured");
        telemetry.Texts.ShouldNotBeEmpty("the telemetry capture is live");
        var texts = logs.SelectMany(entry => entry.Texts).Concat(telemetry.Texts).ToArray();

        foreach (var marker in new[] { world.Marker, providerMarker })
        {
            responses.ShouldAllBe(body => !body.Contains(marker, StringComparison.OrdinalIgnoreCase));
            texts.ShouldAllBe(text => !text.Contains(marker, StringComparison.OrdinalIgnoreCase));
            (await SettingsScan.ScanForMarkerAsync(world.Database, marker)).ShouldBe(0);
        }
    }
}
