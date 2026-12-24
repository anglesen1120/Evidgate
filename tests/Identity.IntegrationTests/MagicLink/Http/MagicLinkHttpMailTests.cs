using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Identity.Login.MagicLink;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Delivery;
using Evidgate.Modules.Notifications;
using Evidgate.Modules.Notifications.Email;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Http;

/// <summary>
/// The real delivery path behind the e-mail sign-in link: the request route hands the link to the bounded
/// dispatcher, the Notifications mailer renders it from the catalogue and sends it through the configured sender.
/// Covers the per-user language, the fragment token opening a session in the requesting browser, a failing sender
/// keeping the uniform 202, suppression making no provider call, and no token, link or address in tables, logs or
/// metric labels.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkHttpMailTests(DatabaseFixture fixture, ITestOutputHelper output)
    : MagicLinkHttpTestBase(fixture)
{
    private readonly ITestOutputHelper _output = output;
    private const string SignInPath = "/sign-in/magic#t=";
    private const string EnglishSubject = "Your Evidgate sign-in link";
    private const string VietnameseSubject = "Liên kết đăng nhập Evidgate của bạn";

    [Fact]
    public async Task EligibleRequest_DeliversOneLocalisedMail_AndItsTokenVerifiesInTheSameBrowser()
    {
        var sender = new RecordingEmailSender();
        var logs = new CapturingLoggerProvider();
        using var probe = new MailMetricProbe();
        using var host = StartMailHost(sender, logs);
        using var client = host.CreateClient();
        const string address = "member-real-mail@example.test";
        var (userId, _) = await SeedActiveMemberAsync(address, preferredLocale: "vi");

        logs.Clear();
        var (response, cookie, elapsed) = await RequestMeasuredAsync(client, address);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        using (response)
        {
            (await response.Content.ReadAsStringAsync(Token)).ShouldBe("{}");
        }

        var mail = await sender.WaitForAsync(1);
        var text = mail.Message.Text;
        var token = TokenFromLink(text);
        var link = LinkFromMail(mail.Message);
        elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(2), "the request must not wait on delivery");
        mail.Message.Recipient.ShouldBe(address);
        mail.Message.Subject.ShouldContain("Liên kết");
        mail.Message.Text.ShouldContain("một lần");
        mail.Message.Text.ShouldContain("trình duyệt");
        mail.Message.Html.ShouldContain(SignInPath);
        mail.Message.Html.ShouldNotContain("<img");
        mail.Message.Html.ShouldNotContain("Acme");
        mail.IdempotencyKey.Length.ShouldBeGreaterThan(16);

        using var verified = await VerifyAsync(client, token, cookie);
        verified.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await SessionCountAsync(userId)).ShouldBe(1);

        await AssertNoLeakAsync([token, link, cookie!, address], logs, probe);
        (await OwnerScalarAsync("select count(*) from public.notification")).ShouldBe(0, "a sign-in link is never stored");
        probe.Count("sent").ShouldBeGreaterThanOrEqualTo(1);

        // Stopping drains the queue, so a second copy of the mail would have been sent by now.
        await host.Services.GetRequiredService<MagicLinkMailDispatcher>().StopAsync(Token);
        sender.Count.ShouldBe(1, "one eligible request sends exactly one mail");
    }

    private async Task AssertNoLeakAsync(
        IReadOnlyList<string> secrets,
        CapturingLoggerProvider logs,
        MailMetricProbe probe)
    {
        var tableText = await AllMailTablesTextAsync();
        var logText = string.Join('\n', logs.Entries.SelectMany(entry => entry.Texts));
        var tagText = string.Join('\n', probe.Tags);
        foreach (var secret in secrets)
        {
            tableText.ShouldNotContain(secret, Case.Insensitive);
            logText.ShouldNotContain(secret, Case.Insensitive);
            tagText.ShouldNotContain(secret, Case.Insensitive);
        }
    }

    [Fact]
    public async Task MailLanguage_FollowsStoredLocale_ThenAcceptLanguage_ThenVietnamese()
    {
        var sender = new RecordingEmailSender();
        using var host = StartMailHost(sender, logs: null);
        using var client = host.CreateClient();

        const string storedVi = "member-locale-stored-vi@example.test";
        await SeedActiveMemberAsync(storedVi, preferredLocale: "vi");
        await RequestAndWaitAsync(client, sender, storedVi, acceptLanguage: "en-US,en;q=0.9");
        sender.Last.Message.Subject.ShouldBe(VietnameseSubject, "the stored preferred locale wins over Accept-Language");

        const string browserEn = "member-locale-browser-en@example.test";
        await SeedActiveMemberAsync(browserEn, preferredLocale: null);
        await RequestAndWaitAsync(client, sender, browserEn, acceptLanguage: "en-US,en;q=0.9");
        sender.Last.Message.Subject.ShouldBe(EnglishSubject, "Accept-Language applies when the account stores none");

        const string fallbackVi = "member-locale-fallback-vi@example.test";
        await SeedActiveMemberAsync(fallbackVi, preferredLocale: null);
        await RequestAndWaitAsync(client, sender, fallbackVi, acceptLanguage: "fr-FR,fr;q=0.9");
        sender.Last.Message.Subject.ShouldBe(VietnameseSubject, "an unsupported browser language falls back to vi");
        sender.Count.ShouldBe(3);
    }

    [Fact]
    public async Task BlockedProvider_DoesNotDelayTheAnswer()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = new RecordingEmailSender { Hold = release.Task };
        using var host = StartMailHost(sender, logs: null);
        using var client = host.CreateClient();
        const string address = "member-blocked-provider@example.test";
        await SeedActiveMemberAsync(address);

        var (response, _, blocked) = await RequestMeasuredAsync(client, address);
        var (unknownResponse, _, unknown) = await RequestMeasuredAsync(client, "nobody@example.test");
        using (response)
        using (unknownResponse)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            unknownResponse.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        sender.Count.ShouldBe(0, "both answers came while the provider was still holding the mail");
        _output.WriteLine(
            $"Answer with a blocked provider {blocked.TotalMilliseconds:F1} ms, unknown address {unknown.TotalMilliseconds:F1} ms");
        blocked.ShouldBeLessThan(TimeSpan.FromSeconds(2));

        release.SetResult();
        await sender.WaitForCountAsync(1, Token);
    }

    [Fact]
    public async Task SenderFailure_KeepsThe202_CountsFailed_AndLogsOnlyTheExceptionType()
    {
        var fake = new ThrowingSignInLinkMailer();
        var logs = new CapturingLoggerProvider();
        using var probe = new MailMetricProbe();
        using var host = StartMailHost(null, logs, services => services.AddSingleton<ISignInLinkMailer>(fake));
        using var client = host.CreateClient();
        const string address = "member-sender-fail@example.test";
        await SeedActiveMemberAsync(address);
        var failedBefore = probe.Count("failed");
        logs.Clear();

        var (response, _, elapsed) = await RequestMeasuredAsync(client, address);
        using (response)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Accepted, "a sender failure keeps the uniform 202");
            (await response.Content.ReadAsStringAsync(Token)).ShouldBe("{}");
        }

        var link = await fake.WaitForLinkAsync();
        var token = TokenFromLink(link);
        await WaitForLogAsync(logs, "Magic-link mail send failed", TimeSpan.FromSeconds(10));
        await probe.WaitForCountAsync("failed", failedBefore + 1, TimeSpan.FromSeconds(10));
        _output.WriteLine($"Request with failing sender took {elapsed.TotalMilliseconds:F1} ms");
        elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(2));

        var logText = string.Join('\n', logs.Entries.SelectMany(entry => entry.Texts));
        logText.ShouldContain(nameof(InvalidOperationException), Case.Sensitive);
        string[] secrets = [address, link, token, "CANARY-DELIVERY"];
        foreach (var secret in secrets)
        {
            logText.ShouldNotContain(secret, Case.Insensitive);
            string.Join('\n', probe.Tags).ShouldNotContain(secret, Case.Insensitive);
        }

        (await OwnerScalarAsync("select count(*) from public.notification")).ShouldBe(0);
        (await OwnerScalarAsync("select count(*) from public.outbox where task_type = 'notification.send'")).ShouldBe(0);
        (await AllMailTablesTextAsync()).ShouldNotContain(address, Case.Insensitive);
        (await AllMailTablesTextAsync()).ShouldNotContain(token, Case.Insensitive);
    }

    [Fact]
    public async Task Mailer_SuppressedAddress_MakesNoProviderCall_AndOtherAddressesStillSend()
    {
        var pepper = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        const string suppressed = "member-suppressed@example.test";
        const string allowed = "member-allowed@example.test";
        var hash = HMACSHA256.HashData(
            Convert.FromBase64String(pepper),
            Encoding.UTF8.GetBytes(suppressed));
        await OwnerExecuteAsync(
            """
            insert into public.email_suppression (address_hash, reason, provider_event_id, payload_hash)
            values (@hash, 'bounce', 'evt-suppressed-1', @payload)
            on conflict do nothing
            """,
            [("hash", hash), ("payload", hash)]);

        var sender = new RecordingEmailSender();
        await using var dataSource = new NpgsqlDataSourceBuilder(Fixture.AppConnectionString).Build();
        using var services = new ServiceCollection()
            .AddSingleton<IEmailSender>(sender)
            .BuildServiceProvider();
        var mailer = BuildMailer(dataSource, services, pepper);
        var link = new Uri("https://app.evidgate.test/sign-in/magic#t=" + new string('B', 43));

        (await mailer.SendAsync(suppressed, "en", link, Token)).ShouldBe(SignInLinkMailOutcome.Suppressed);
        sender.Count.ShouldBe(0, "a suppressed address never reaches the provider");

        (await mailer.SendAsync(allowed, "en", link, Token)).ShouldBe(SignInLinkMailOutcome.Sent);
        sender.Count.ShouldBe(1);
        sender.Last.Message.Subject.ShouldBe(EnglishSubject);
        sender.Last.Message.Text.ShouldContain(link.AbsoluteUri);
        (await OwnerScalarAsync("select count(*) from public.notification")).ShouldBe(0);

        sender.Failure = (_, _) => new InvalidOperationException("provider unavailable");
        // The fault reaches the dispatcher, which counts it and logs its type only.
        await Should.ThrowAsync<InvalidOperationException>(() => mailer.SendAsync(allowed, "en", link, Token));
        sender.Failure = null;
    }

    private MagicLinkHttpHost StartMailHost(
        RecordingEmailSender? sender,
        CapturingLoggerProvider? logs,
        Action<IServiceCollection>? extra = null)
    {
        var pepper = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        return MagicLinkHttpHost.Start(
            Fixture,
            logProvider: logs,
            emailEnabled: true,
            suppressionPepper: pepper,
            configureServices: services =>
            {
                if (sender is not null)
                {
                    services.AddSingleton<IEmailSender>(sender);
                }

                extra?.Invoke(services);
            });
    }

    private static SignInLinkMailer BuildMailer(
        NpgsqlDataSource dataSource,
        IServiceProvider services,
        string pepper)
    {
        var options = Options.Create(new NotificationOptions { EmailEnabled = true, SuppressionPepper = pepper });
        var secrets = new EnvironmentSecretProvider(
            name => name == SecretNames.ResendApiKey ? "re_test_key" : null);
        return new SignInLinkMailer(
            options,
            services.GetRequiredService<IServiceScopeFactory>(),
            new EmailSuppressions(options, dataSource),
            new DeploymentMailSenderResolver(options, secrets, new ProductionEnvironment()));
    }

    private static async Task RequestAndWaitAsync(
        HttpClient client,
        RecordingEmailSender sender,
        string address,
        string acceptLanguage)
    {
        var expected = sender.Count + 1;
        using var request = new HttpRequestMessage(HttpMethod.Post, RequestPath);
        request.Headers.Add("User-Agent", UserAgent);
        request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue(acceptLanguage.Split(',')[0].Split(';')[0], 1));
        request.Content = new StringContent($$"""{"email":"{{address}}"}""", Encoding.UTF8);
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");
        using var response = await client.SendAsync(request, Token);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await sender.WaitForCountAsync(expected, Token);
    }

    private static async Task<(HttpResponseMessage Response, string? Cookie, TimeSpan Elapsed)> RequestMeasuredAsync(
        HttpClient client,
        string address)
    {
        var started = Stopwatch.GetTimestamp();
        var response = await RequestAsync(client, address);
        var elapsed = Stopwatch.GetElapsedTime(started);
        return (response, MagicCookieValue(response), elapsed);
    }

    private async Task<string> AllMailTablesTextAsync()
    {
        await using var connection = new NpgsqlConnection(Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            select coalesce(string_agg(c::text, ' '), '') from public.magic_link_challenge c
            union all select coalesce(string_agg(t::text, ' '), '') from public.magic_link_throttle t
            union all select coalesce(string_agg(a::text, ' '), '') from public.audit_log a
            union all select coalesce(string_agg(n::text, ' '), '') from public.notification n
            union all select coalesce(string_agg(o::text, ' '), '') from public.outbox o
            union all select coalesce(string_agg(p::text, ' '), '') from public.notification_preference p
            union all select coalesce(string_agg(s::text, ' '), '') from public.email_suppression s
            union all select coalesce(string_agg(i::text, ' '), '') from public.invite_mail_admission i
            union all select coalesce(string_agg(k::text, ' '), '') from public.task k
            """;
        await using var reader = await command.ExecuteReaderAsync(Token);
        var parts = new List<string>();
        while (await reader.ReadAsync(Token))
        {
            parts.Add(reader.GetString(0));
        }

        return string.Join(' ', parts);
    }

    private static async Task WaitForLogAsync(CapturingLoggerProvider logs, string fragment, TimeSpan timeout)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * timeout.TotalSeconds);
        while (!logs.Entries.Any(entry => entry.Message.Contains(fragment, StringComparison.Ordinal)))
        {
            if (Stopwatch.GetTimestamp() > deadline)
            {
                throw new TimeoutException($"no log line containing '{fragment}'");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(10), Token);
        }
    }

    private static string TokenFromLink(string text)
    {
        var marker = text.IndexOf(SignInPath, StringComparison.Ordinal);
        marker.ShouldBeGreaterThanOrEqualTo(0, "the mail must carry the sign-in link");
        var start = marker + SignInPath.Length;
        while (start < text.Length && !char.IsAsciiLetterOrDigit(text[start]) && text[start] != '_' && text[start] != '-')
        {
            start++;
        }

        var end = start;
        while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] is '_' or '-'))
        {
            end++;
        }

        end.ShouldBeGreaterThan(start);
        return text[start..end];
    }

    private static string LinkFromMail(EmailMessage message)
    {
        var marker = message.Text.IndexOf(SignInPath, StringComparison.Ordinal);
        marker.ShouldBeGreaterThanOrEqualTo(0);
        var start = message.Text.LastIndexOf("https://", marker, StringComparison.Ordinal);
        start.ShouldBeGreaterThanOrEqualTo(0);
        var end = message.Text.IndexOfAny([' ', '\r', '\n'], marker);
        return end < 0 ? message.Text[start..] : message.Text[start..end];
    }

    private sealed class ProductionEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";

        public string ApplicationName { get; set; } = "Identity.IntegrationTests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    internal sealed class RecordingEmailSender : IEmailSender
    {
        private readonly object _gate = new();
        private readonly List<CapturedEmail> _mails = [];
        private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Func<string, string, Exception>? Failure { get; set; }

        /// <summary>A send does not finish until this completes.</summary>
        public Task? Hold { get; set; }

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _mails.Count;
                }
            }
        }

        public CapturedEmail Last
        {
            get
            {
                lock (_gate)
                {
                    return _mails[^1];
                }
            }
        }

        public async Task<CapturedEmail> WaitForAsync(int count)
        {
            await WaitForCountAsync(count, TestContext.Current.CancellationToken);
            lock (_gate)
            {
                return _mails[count - 1];
            }
        }

        public async Task WaitForCountAsync(int count, CancellationToken cancellationToken)
        {
            var deadline = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 10d);
            while (true)
            {
                Task wait;
                lock (_gate)
                {
                    if (_mails.Count >= count)
                    {
                        return;
                    }

                    wait = _changed.Task;
                }

                if (Stopwatch.GetTimestamp() > deadline)
                {
                    throw new TimeoutException($"the sender never received {count} mail(s)");
                }

                await wait.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
        }

        public async Task<EmailSendResult> SendAsync(
            EmailMessage message,
            string idempotencyKey,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(message);

            if (Failure is { } failure)
            {
                throw failure(message.Recipient, message.Text);
            }

            if (Hold is { } hold)
            {
                await hold.WaitAsync(cancellationToken);
            }

            int count;
            lock (_gate)
            {
                _mails.Add(new CapturedEmail(message, idempotencyKey));
                count = _mails.Count;
                var previous = _changed;
                _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                previous.TrySetResult();
            }

            return new EmailSendResult(EmailSendOutcome.Sent, "test-" + count);
        }
    }

}
