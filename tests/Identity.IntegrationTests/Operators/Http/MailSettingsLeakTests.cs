using System.Net;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>A draft key and a provider error body never leak into responses, history, audit rows or logs.</summary>
[Trait("Category", "Docker")]
public sealed class MailSettingsLeakTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Markers_in_the_key_and_provider_body_never_reach_responses_history_audit_or_logs()
    {
        await using var world = await SettingsWorld.CreateAsync(fixture);
        var logs = new CapturingLoggerProvider();
        var handler = new MailProviderStubHandler();
        var host = world.NewHost(MailSettings.HostConfig(handler, logs));
        var actor = await world.SignInOperatorAsync(host);
        var baseline = await MailSettings.ViewAsync(actor);
        baseline.Status.ShouldBe(HttpStatusCode.OK, baseline.Body);
        var keyMarker = MailSettings.Marker("key-marker");
        var bodyMarker = MailSettings.Marker("body-marker");
        handler.Responder = (call, _) => Task.FromResult(call.IsDomainList
            ? MailProviderStubHandler.Json(
                HttpStatusCode.Unauthorized,
                "{\"name\":\"validation_error\",\"message\":\"" + bodyMarker + "\"}")
            : MailProviderStubHandler.Accepted());

        var refused = await MailSettings.PublishAsync(actor, baseline.ETag, MailSettings.PublishJson(key: keyMarker));

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("settings_check_failed");
        AiSettingsHttp.ProblemPath(refused).ShouldBe("/secrets/" + MailSettings.ApiKey);
        AiSettingsHttp.ProblemReason(refused).ShouldBe("invalid_credential");

        handler.Responder = null;
        var published = await MailSettings.PublishAsync(
            actor, baseline.ETag, MailSettings.PublishJson(key: MailSettings.Marker("clean")));
        published.Status.ShouldBe(HttpStatusCode.OK, published.Body);
        var sender = host.Services.GetRequiredService<IEmailSender>();
        var sent = await sender.SendAsync(
            new EmailMessage { Recipient = "member@example.test", Subject = "Hi", Text = "Text", Html = "<p>Hi</p>" },
            "leak-send",
            Token);
        sent.Outcome.ShouldBe(EmailSendOutcome.Sent);
        var view = await MailSettings.ViewAsync(actor);
        var history = await MailSettings.HistoryAsync(actor);
        history.Status.ShouldBe(HttpStatusCode.OK, history.Body);

        var bodies = new[] { baseline.Body, refused.Body, published.Body, view.Body, history.Body };
        var logged = logs.Entries.SelectMany(entry => entry.Texts).ToArray();
        foreach (var marker in new[] { keyMarker, bodyMarker })
        {
            bodies.ShouldAllBe(body => !body.Contains(marker, StringComparison.Ordinal));
            logged.ShouldAllBe(text => !text.Contains(marker, StringComparison.Ordinal));
            (await SettingsScan.ScanForMarkerAsync(world.Database, marker)).ShouldBe(0);
        }
    }
}
