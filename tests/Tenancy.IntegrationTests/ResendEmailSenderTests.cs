using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Notifications;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Email;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The Resend adapter: request shape, classification, bounds, cancellation, secret hygiene and wiring.</summary>
public sealed partial class ResendEmailSenderTests
{
    private const string Key = "re_secret_canary_key";
    private const string From = "Evidgate <no-reply@evidgate.test>";
    private const string Idem = "notification-42";

    private static readonly string[] SoleRecipient = ["invitee@example.test"];
    private static readonly string[] PayloadProperties = ["from", "to", "subject", "text", "html"];

    [Fact]
    public async Task SendAsync_PostsPinnedRequestWithBearerKeyIdempotencyAndJsonPayload()
    {
        using var rig = new Rig((_, _) => Json(HttpStatusCode.OK, "{\"id\":\"email-123\"}"));
        var message = Message(text: "Plain body", html: "<p>Html body</p>");
        var result = await Send(rig, message);

        AssertResult(result, EmailSendOutcome.Sent, null);
        result.ProviderMessageId.ShouldBe("email-123");
        result.RetryAfter.ShouldBeNull();
        var request = rig.Handler.Requests.ShouldHaveSingleItem();
        request.Method.ShouldBe(HttpMethod.Post);
        request.Uri.ShouldBe(new Uri("https://api.resend.com/emails"));
        request.Authorization.ShouldBe("Bearer " + Key);
        request.IdempotencyKey.ShouldBe(Idem);
        request.ContentType.ShouldBe("application/json; charset=utf-8");

        using var document = JsonDocument.Parse(request.Body!);
        var root = document.RootElement;
        root.GetProperty("from").GetString().ShouldBe(From);
        root.GetProperty("to").EnumerateArray().Select(item => item.GetString())
            .ShouldBe(SoleRecipient);
        root.GetProperty("subject").GetString().ShouldBe(message.Subject);
        root.GetProperty("text").GetString().ShouldBe(message.Text);
        root.GetProperty("html").GetString().ShouldBe(message.Html);
        root.EnumerateObject().Select(property => property.Name)
            .ShouldBe(PayloadProperties);
        rig.Secrets.Names.ShouldBe(new[] { SecretNames.ResendApiKey });
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-json")]
    [InlineData("{}")]
    [InlineData("{\"id\":\"\"}")]
    public async Task SendAsync_2xxWithoutReadableId_ReturnsRetryableUnreadable(string body)
    {
        using var rig = new Rig((_, _) => Json(HttpStatusCode.OK, body));
        var result = await Send(rig);
        AssertResult(result, EmailSendOutcome.Retryable, "provider_response_unreadable");
    }

    [Theory]
    [InlineData(302, EmailSendOutcome.Permanent, "provider_rejected_302")]
    [InlineData(400, EmailSendOutcome.Permanent, "provider_rejected_400")]
    [InlineData(422, EmailSendOutcome.Permanent, "provider_rejected_422")]
    [InlineData(408, EmailSendOutcome.Retryable, "provider_retryable_408")]
    [InlineData(425, EmailSendOutcome.Retryable, "provider_retryable_425")]
    [InlineData(429, EmailSendOutcome.Retryable, "provider_retryable_429")]
    [InlineData(500, EmailSendOutcome.Retryable, "provider_retryable_500")]
    [InlineData(503, EmailSendOutcome.Retryable, "provider_retryable_503")]
    public async Task SendAsync_ProviderStatus_ClassifiesAsSpecified(
        int status, EmailSendOutcome outcome, string errorCode)
    {
        using var rig = new Rig((_, _) => Json((HttpStatusCode)status, "{}"));
        var result = await Send(rig);
        AssertResult(result, outcome, errorCode);
    }

    [Theory]
    [InlineData("{\"name\":\"concurrent_idempotent_requests\"}", EmailSendOutcome.Retryable, "provider_conflict_retry")]
    [InlineData("{\"name\":\"invalid_idempotent_request\"}", EmailSendOutcome.Permanent, "provider_rejected_409")]
    [InlineData("{\"name\":\"unknown_name\"}", EmailSendOutcome.Permanent, "provider_rejected_409")]
    [InlineData("not-json", EmailSendOutcome.Permanent, "provider_rejected_409")]
    public async Task SendAsync_409_ClassifiesByErrorName(string body, EmailSendOutcome outcome, string errorCode)
    {
        using var rig = new Rig((_, _) => Json(
            HttpStatusCode.Conflict,
            body,
            response => response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7))));
        var result = await Send(rig);
        AssertResult(result, outcome, errorCode);
        result.RetryAfter.ShouldBe(outcome == EmailSendOutcome.Retryable ? TimeSpan.FromSeconds(7) : null);
    }

    [Fact]
    public async Task SendAsync_RetryAfterDeltaAndDate_ArePassedThrough()
    {
        using var delta = new Rig((_, _) => Json(
            HttpStatusCode.TooManyRequests,
            "{}",
            response => response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30))));
        var deltaResult = await Send(delta);
        deltaResult.Outcome.ShouldBe(EmailSendOutcome.Retryable);
        deltaResult.RetryAfter.ShouldBe(TimeSpan.FromSeconds(30));

        var date = delta.Clock.GetUtcNow().AddSeconds(90);
        using var dated = new Rig((_, _) => Json(
            HttpStatusCode.ServiceUnavailable,
            "{}",
            response => response.Headers.RetryAfter = new RetryConditionHeaderValue(date)));
        (await Send(dated)).RetryAfter.ShouldBe(TimeSpan.FromSeconds(90));
    }

    [Fact]
    public async Task SendAsync_ClientOrBodyTimeout_ReturnsRetryableTimeout()
    {
        using var stalled = new ProbeStream(endless: false);
        using var slow = new Rig(
            async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK);
            },
            clientTimeout: TimeSpan.FromMilliseconds(80));
        AssertResult(await Send(slow), EmailSendOutcome.Retryable, "provider_timeout");
        slow.Handler.Calls.ShouldBe(1);

        using var slowBody = new Rig(
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ProbeContent(stalled),
            }),
            responseReadTimeout: TimeSpan.FromMilliseconds(80));
        AssertResult(await Send(slowBody), EmailSendOutcome.Retryable, "provider_timeout");
    }

    [Fact]
    public async Task SendAsync_OversizedResponse_StopsAtTheBoundAndIsRetryable()
    {
        using var endless = new ProbeStream(endless: true);
        using var rig = new Rig((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ProbeContent(endless),
        }));
        var result = await Send(rig);
        AssertResult(result, EmailSendOutcome.Retryable, "provider_response_unreadable");
        endless.BytesRead.ShouldBeLessThanOrEqualTo(ResendEmailSender.MaxResponseBytes + 8192);
    }

    [Fact]
    public async Task SendAsync_Cancellation_PropagatesWithoutCallWhenAlreadyCancelled()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var rig = new Rig(async (_, cancellationToken) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var preCancelled = new CancellationTokenSource();
        await preCancelled.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(
            () => rig.Sender.SendAsync(Message(), Idem, preCancelled.Token));
        rig.Handler.Calls.ShouldBe(0);

        using var cancellation = new CancellationTokenSource();
        var send = rig.Sender.SendAsync(Message(), Idem, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(
            async () => await send.WaitAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SendAsync_OffOrUnconfigured_ReturnsWithoutCallOrSecretRead()
    {
        using var disabled = new Rig(Ok, enabled: false);
        AssertResult(await Send(disabled), EmailSendOutcome.Retryable, "mail_disabled");
        disabled.Handler.Calls.ShouldBe(0);
        disabled.Secrets.Names.ShouldBeEmpty();

        foreach (var from in new[] { null, "   ", "Evidgate\r\nBcc: x@y.test" })
        {
            using var noFrom = new Rig(Ok, from: from);
            AssertResult(await Send(noFrom), EmailSendOutcome.Retryable, "provider_not_configured");
            noFrom.Handler.Calls.ShouldBe(0);
            noFrom.Secrets.Names.ShouldBeEmpty();
        }

        foreach (var key in new[] { null, "", "re_key\nX: y", "re key" })
        {
            using var noKey = new Rig(Ok, key: key);
            AssertResult(await Send(noKey), EmailSendOutcome.Retryable, "provider_not_configured");
            noKey.Handler.Calls.ShouldBe(0);
            noKey.Secrets.Names.ShouldBe(new[] { SecretNames.ResendApiKey });
        }
    }

    [Theory]
    [InlineData("bad\r\nBcc: x@example.test", null, null, "invalid_recipient")]
    [InlineData("bad address@example.test", null, null, "invalid_recipient")]
    [InlineData(null, "Hi\r\nBcc: x", null, "invalid_subject")]
    [InlineData(null, "   ", null, "invalid_subject")]
    [InlineData(null, null, "bad\r\nkey", "invalid_idempotency_key")]
    [InlineData(null, null, "has space", "invalid_idempotency_key")]
    public async Task SendAsync_InvalidMessageOrKey_IsPermanentWithoutCallOrSecretRead(
        string? recipient, string? subject, string? key, string errorCode)
    {
        using var rig = new Rig(Ok);
        var message = Message(recipient ?? "invitee@example.test", subject ?? "Invitation");
        var result = await rig.Sender.SendAsync(message, key ?? Idem, TestContext.Current.CancellationToken);
        AssertResult(result, EmailSendOutcome.Permanent, errorCode);
        rig.Handler.Calls.ShouldBe(0);
        rig.Secrets.Names.ShouldBeEmpty();
    }

    [Fact]
    public async Task SendAsync_KeyNeverAppearsInResultsOrExceptionText()
    {
        const string canary = "re_canary_should_never_show";
        using var success = new Rig((_, _) => Json(HttpStatusCode.OK, "{\"id\":\"email-1\"}"), key: canary);
        using var rejected = new Rig((_, _) => Json(HttpStatusCode.UnprocessableEntity, "{}"), key: canary);
        using var unreachable = new Rig((_, _) => throw new HttpRequestException("boom " + canary), key: canary);
        using var secretFailure = new Rig(Ok, key: canary);
        secretFailure.Secrets.Throw = true;
        var unreachableResult = await Send(unreachable);
        AssertResult(unreachableResult, EmailSendOutcome.Retryable, "provider_unreachable");

        foreach (var rig in new[] { success, rejected, unreachable, secretFailure })
        {
            var result = await Send(rig);
            (result + " " + result.ProviderMessageId + " " + result.ErrorCode).ShouldNotContain(canary);
        }

        AssertResult(await Send(secretFailure), EmailSendOutcome.Retryable, "provider_not_configured");
        (await success.Sender.SendAsync(Message(), new string('a', 256), TestContext.Current.CancellationToken))
            .Outcome.ShouldBe(EmailSendOutcome.Sent);
        AssertResult(
            await success.Sender.SendAsync(Message(), new string('a', 257), TestContext.Current.CancellationToken),
            EmailSendOutcome.Permanent,
            "invalid_idempotency_key");
    }

    [Theory]
    [InlineData("https://api.resend.com/emails", true)]
    [InlineData("http://api.resend.com/emails", false)]
    [InlineData("https://api.resend.com.evil.test/emails", false)]
    [InlineData("https://api.resend.com:8443/emails", false)]
    [InlineData("https://user@api.resend.com/emails", false)]
    [InlineData(null, false)]
    public void IsPinnedDestination_AllowsOnlyResendOverHttps(string? value, bool expected)
    {
        var uri = value is null ? null : new Uri(value, UriKind.RelativeOrAbsolute);
        ResendEmailSender.IsPinnedDestination(uri).ShouldBe(expected);
    }

    [Fact]
    public void AddEmailSender_Development_RegistersCaptureOnly()
    {
        var services = new ServiceCollection();
        services.AddEmailSender(Configuration(), HealingLlmTestConfiguration.Host(Environments.Development));
        services.AddSingleton<IMailSenderResolver>(new NullResolver());
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IEmailSender>().ShouldBeOfType<CaptureEmailSender>();
        provider.GetServices<IEmailSender>().Count().ShouldBe(1);
        provider.GetService<ResendEmailSender>().ShouldBeNull();
        provider.GetRequiredService<CaptureEmailSender>().ShouldNotBeNull();
    }

    [Fact]
    public void AddEmailSender_Production_RegistersResendWithAPinnedClientOnly()
    {
        var services = new ServiceCollection();
        services.AddEmailSender(Configuration(), HealingLlmTestConfiguration.Host(Environments.Production));
        services.AddSingleton<IMailSenderResolver>(new NullResolver());
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IEmailSender>().ShouldBeOfType<ResendEmailSender>();
        provider.GetServices<IEmailSender>().Count().ShouldBe(1);
        provider.GetService<CaptureEmailSender>().ShouldBeNull();

        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(ResendEmailSender));
        client.Timeout.ShouldBe(TimeSpan.FromSeconds(10));
        var handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(nameof(ResendEmailSender));
        try
        {
            var names = new List<string>();
            var current = handler;
            while (current is not null)
            {
                names.Add(current.GetType().Name);
                current = (current as DelegatingHandler)?.InnerHandler;
            }

            names.ShouldNotContain(name => name.Contains("Logging", StringComparison.Ordinal));
            var transport = handler;
            while (transport is DelegatingHandler delegating)
            {
                transport = delegating.InnerHandler!;
            }

            var sockets = transport.ShouldBeOfType<SocketsHttpHandler>();
            sockets.AllowAutoRedirect.ShouldBeFalse();
            sockets.UseCookies.ShouldBeFalse();
            sockets.UseProxy.ShouldBeFalse();
            sockets.ActivityHeadersPropagator.ShouldBeNull();
        }
        finally
        {
            handler.Dispose();
        }
    }

    [Fact]
    public async Task CaptureSender_KeepsBoundedRecentMessagesAndLogsOnlyTheEvent()
    {
        var logger = new RecordingLogger();
        var sender = new CaptureEmailSender(logger, new NullResolver());
        for (var index = 0; index < CaptureEmailSender.Capacity + 2; index++)
        {
            var message = Message(
                $"user{index}@example.test",
                $"Subject {index}",
                $"secret body {index}",
                "<p>secret https://app.test/invite#invite_token=tok</p>");
            var result = await sender.SendAsync(message, $"key-{index}", TestContext.Current.CancellationToken);
            result.Outcome.ShouldBe(EmailSendOutcome.Sent);
            result.ProviderMessageId.ShouldNotBeNullOrEmpty();
        }

        sender.Captured.Count.ShouldBe(CaptureEmailSender.Capacity);
        sender.Captured[0].Message.Recipient.ShouldBe("user2@example.test");
        sender.Captured[^1].IdempotencyKey.ShouldBe($"key-{CaptureEmailSender.Capacity + 1}");
        logger.Entries.Count.ShouldBe(CaptureEmailSender.Capacity + 2);
        logger.Entries.ShouldAllBe(entry => entry.EventId.Id == 2810);
        foreach (var entry in logger.Entries)
        {
            entry.Message.ShouldBe("development email captured");
            entry.Message.ShouldNotContain("user");
            entry.Message.ShouldNotContain("secret");
        }

        sender.Clear();
        sender.Captured.ShouldBeEmpty();
    }

    [Fact]
    public async Task SendAsync_PinnedRevision_IsPassedToTheResolver_AndAStaleRefusalIsPermanentWithoutCall()
    {
        var pinned = Guid.CreateVersion7();
        var handler = new StubHandler(Ok);
        using var http = new HttpClient(handler);
        var options = Options.Create(new NotificationOptions { EmailEnabled = true, From = From });
        var clock = new FakeTimeProvider();
        var staleResolver = new FixedResolver(MailSenderResolution.Refused("configuration_changed", permanent: true));
        var stale = new ResendEmailSender(http, staleResolver, options, clock);
        var message = Message(revision: pinned);

        var refused = await stale.SendAsync(message, Idem, TestContext.Current.CancellationToken);

        AssertResult(refused, EmailSendOutcome.Permanent, "configuration_changed");
        staleResolver.LastPinned.ShouldBe(pinned);
        handler.Calls.ShouldBe(0);

        var binding = new MailSenderBinding("Evidgate <new@mail.evidgate.test>", "re_published_key", pinned);
        var active = new ResendEmailSender(http, new FixedResolver(MailSenderResolution.Ready(binding)), options, clock);
        var sent = await active.SendAsync(message, Idem, TestContext.Current.CancellationToken);

        AssertResult(sent, EmailSendOutcome.Sent, null);
        var request = handler.Requests.ShouldHaveSingleItem();
        request.Authorization.ShouldBe("Bearer re_published_key");
        using var document = JsonDocument.Parse(request.Body!);
        document.RootElement.GetProperty("from").GetString().ShouldBe("Evidgate <new@mail.evidgate.test>");
    }

    [Fact]
    public async Task CaptureSender_StalePinnedRevision_IsPermanentAndNotCaptured()
    {
        var logger = new RecordingLogger();
        var pinned = Guid.CreateVersion7();
        var message = Message(revision: pinned);
        var staleResolver = new FixedResolver(MailSenderResolution.Refused("configuration_changed", permanent: true));
        var stale = new CaptureEmailSender(logger, staleResolver);

        var refused = await stale.SendAsync(message, Idem, TestContext.Current.CancellationToken);

        AssertResult(refused, EmailSendOutcome.Permanent, "configuration_changed");
        stale.Captured.ShouldBeEmpty();

        var readyBinding = new MailSenderBinding(From, Key, pinned);
        var ready = new CaptureEmailSender(logger, new FixedResolver(MailSenderResolution.Ready(readyBinding)));
        (await ready.SendAsync(message, Idem, TestContext.Current.CancellationToken)).Outcome
            .ShouldBe(EmailSendOutcome.Sent);
        ready.Captured.Count.ShouldBe(1);
    }

    private static void AssertResult(EmailSendResult result, EmailSendOutcome outcome, string? errorCode)
    {
        result.Outcome.ShouldBe(outcome);
        result.ErrorCode.ShouldBe(errorCode);
    }

    private static async Task<EmailSendResult> Send(Rig rig, EmailMessage? message = null) =>
        await rig.Sender.SendAsync(message ?? Message(), Idem, TestContext.Current.CancellationToken);

    private static EmailMessage Message(
        string? recipient = null, string? subject = null, string? text = null, string? html = null, Guid? revision = null) => new()
        {
            Recipient = recipient ?? "invitee@example.test",
            Subject = subject ?? "Invitation to join Acme",
            Text = text ?? "Plain body https://app.evidgate.test/invite#invite_token=tok",
            Html = html ?? "<p>Html body</p>",
            ConfigurationRevision = revision,
        };

    private static Task<HttpResponseMessage> Ok(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Json(HttpStatusCode.OK, "{\"id\":\"email-123\"}");

    private static Task<HttpResponseMessage> Json(
        HttpStatusCode status, string body, Action<HttpResponseMessage>? configure = null)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        configure?.Invoke(response);
        return Task.FromResult(response);
    }

    private static IConfiguration Configuration() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["EVIDGATE:Notifications:EmailEnabled"] = "true",
            ["EVIDGATE:Notifications:From"] = From,
        }).Build();
}
