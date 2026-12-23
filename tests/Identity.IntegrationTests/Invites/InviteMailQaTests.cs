using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Invites;

/// <summary>
/// Boundaries of the invite mail: an HTTP mint never sends and writes no
/// notification row before the two tasks run; the notification's expiry is the invite's own expiry; explicit
/// <c>expired</c>/<c>removed</c> statuses never mail; a resend before the first notify sends only the new token;
/// a hostile organisation name stays text/escaped in a real Vietnamese mail; and no log, trace, metric or DB
/// column outside <c>recipient_email</c> carries the address, token or link.
/// </summary>
[Trait("Category", "Docker")]
public sealed class InviteMailQaTests : InviteMailTestBase
{
    public InviteMailQaTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    [Fact]
    public async Task InviteCreate_DoesNotSendOrWriteNotificationRow_UntilBothTasksRun()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";
        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null);
        using var client = factory.CreateClient();

        var (membershipId, _) = await CreateInviteAsync(client, org, email, "create-1");

        sender.Sent.ShouldBeEmpty("the HTTP request never calls the provider");
        (await ScalarOwnerAsync<long>(
            "select count(*) from public.notification where org_id = @org",
            ("org", org))).ShouldBe(0, "the request writes only the identity.invite.notify outbox row");
        (await ScalarOwnerAsync<long>(
            "select count(*) from public.outbox where org_id = @org and task_type = 'notification.send'",
            ("org", org))).ShouldBe(0);
        (await ScalarOwnerAsync<long>(
            "select count(*) from public.outbox where org_id = @org and task_type = 'identity.invite.notify'",
            ("org", org))).ShouldBe(1);

        await RunInviteNotifyAsync(factory, org, membershipId, 1);

        sender.Sent.ShouldBeEmpty("building the notification row never calls the provider");
        (await NotificationAsync(org, membershipId, 1) ?? throw new InvalidOperationException("no notification row")).GetProperty("state").GetString().ShouldBe("pending");
        (await ScalarOwnerAsync<long>(
            "select count(*) from public.outbox where org_id = @org and task_type = 'notification.send'",
            ("org", org))).ShouldBe(1);

        (await RunNotificationSendsAsync(factory, org)).ShouldBe(1);
        sender.Sent.Count.ShouldBe(1);
        (await NotificationAsync(org, membershipId, 1) ?? throw new InvalidOperationException("no notification row")).GetProperty("state").GetString().ShouldBe("sent");
    }

    [Fact]
    public async Task InviteNotification_ExpiresAtMatchesMembershipInviteExpiry()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";
        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null);
        using var client = factory.CreateClient();

        var (membershipId, _) = await CreateInviteAsync(client, org, email, "create-1");
        await RunInviteNotifyAsync(factory, org, membershipId, 1);

        var key = NotificationKey(membershipId, 1);
        var sameInstant = await ScalarOwnerAsync<bool>(
            """
            select n.expires_at = m.invite_expires_at
              from public.notification n
              join public.membership m on m.org_id = n.org_id and m.id = @id
             where n.org_id = @org and n.notification_key = @key
            """,
            ("org", org), ("id", membershipId), ("key", key));
        sameInstant.ShouldBeTrue("the notification expires with the invite, not 24 hours after it was filed");
    }

    [Fact]
    public async Task InviteMail_CreatedWhileMailOff_ThenMailOn_FailsSecretUnavailable()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";
        var sender = new SpyEmailSender();
        Guid membershipId;
        await using (var offFactory = StartHost(org, sender, logs: null, emailEnabled: false))
        {
            using var offClient = offFactory.CreateClient();
            (membershipId, _) = await CreateInviteAsync(offClient, org, email, "create-1");
            (await SealedCountAsync(org, membershipId)).ShouldBe(0, "no sealed token is stored while mail is off");
            await RunInviteNotifyAsync(offFactory, org, membershipId, 1);
        }

        sender.Sent.ShouldBeEmpty();

        await using (var onFactory = StartHost(org, sender, logs: null, emailEnabled: true))
        {
            (await RunNotificationSendsAsync(onFactory, org)).ShouldBe(1);

            sender.Sent.ShouldBeEmpty();
            var notification = await NotificationAsync(org, membershipId, 1)
                ?? throw new InvalidOperationException("no notification row");
            notification.GetProperty("state").GetString().ShouldBe("failed");
            notification.GetProperty("last_error_code").GetString().ShouldBe("secret_unavailable");
            (await SealedCountAsync(org, membershipId)).ShouldBe(0);
        }
    }

    [Theory]
    [InlineData("expired", "invite_expired")]
    [InlineData("removed", "invite_revoked")]
    public async Task InviteMail_ExplicitTerminalStatus_NoMailFailedWithReason(
        string status,
        string expectedCode)
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";
        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null);
        using var client = factory.CreateClient();

        var (membershipId, _) = await CreateInviteAsync(client, org, email, "create-1");
        await RunInviteNotifyAsync(factory, org, membershipId, 1);

        await Fixture.SeedAsync(
            "update public.membership set status = @status where id = @id and org_id = @org",
            [("status", status), ("id", membershipId), ("org", org)],
            Token);

        (await RunNotificationSendsAsync(factory, org)).ShouldBe(1);

        sender.Sent.ShouldBeEmpty();
        var notification = await NotificationAsync(org, membershipId, 1) ?? throw new InvalidOperationException("no notification row");
        notification.GetProperty("state").GetString().ShouldBe("failed");
        notification.GetProperty("last_error_code").GetString().ShouldBe(expectedCode);
        (await SealedCountAsync(org, membershipId)).ShouldBe(0);
    }

    [Fact]
    public async Task InviteMail_ResendBeforeFirstNotify_MailsOnlyTheNewToken()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";
        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null);
        using var client = factory.CreateClient();

        var (membershipId, firstToken) = await CreateInviteAsync(client, org, email, "create-1");

        string secondToken;
        using (var resend = await PostIdempotentAsync(
                   client,
                   $"/v1/orgs/{org}/memberships/{membershipId}/resend",
                   "resend-1",
                   Token))
        {
            var body = await resend.Content.ReadAsStringAsync(Token);
            resend.StatusCode.ShouldBe(HttpStatusCode.Accepted, body);
            using var document = JsonDocument.Parse(body);
            secondToken = document.RootElement.GetProperty("invite_token").GetString()!;
        }

        secondToken.ShouldNotBe(firstToken);
        (await SealedVersionAsync(org, membershipId)).ShouldBe(2, "the resend replaced the sealed row before any notify ran");

        await RunInviteNotifyAsync(factory, org, membershipId, 1);
        await RunInviteNotifyAsync(factory, org, membershipId, 2);

        (await RunNotificationSendsAsync(factory, org)).ShouldBe(2);
        sender.Sent.Count.ShouldBe(1, "only the newer mint mails");
        InviteTokenFromMail(sender.Sent[0]).ShouldBe(secondToken);

        var stale = await NotificationAsync(org, membershipId, 1) ?? throw new InvalidOperationException("no notification row");
        stale.GetProperty("state").GetString().ShouldBe("failed");
        stale.GetProperty("last_error_code").GetString().ShouldBe("invite_superseded");
        var fresh = await NotificationAsync(org, membershipId, 2) ?? throw new InvalidOperationException("no notification row");
        fresh.GetProperty("state").GetString().ShouldBe("sent");
        (await SealedCountAsync(org, membershipId)).ShouldBe(0);
    }

    [Fact]
    public async Task InviteMail_HostileOrganizationName_StaysTextAndEscapedMarkupInVietnameseMail()
    {
        const string hostile = "Công ty <script>alert('x')</script> & \"Co\"";
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";
        await SeedAccountAsync(email, "vi");
        await Fixture.SeedAsync(
            "update public.organization set name = @name where id = @org",
            [("name", hostile), ("org", org)],
            Token);
        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null);
        using var client = factory.CreateClient();

        var (membershipId, _) = await CreateInviteAsync(client, org, email, "create-1");
        await RunInviteNotifyAsync(factory, org, membershipId, 1);
        (await RunNotificationSendsAsync(factory, org)).ShouldBe(1);

        var mail = sender.Sent.ShouldHaveSingleItem();
        mail.Subject.ShouldContain(hostile);
        mail.Subject.ShouldNotContain("\n");
        mail.Subject.ShouldNotContain("\r");
        mail.Text.ShouldContain("Xin chào");
        mail.Text.ShouldContain(hostile);
        CountOf(mail.Text, "invite_token=").ShouldBe(1);
        mail.Html.ShouldContain("Công ty &lt;script&gt;alert(&#x27;x&#x27;)&lt;/script&gt; &amp;");
        mail.Html.ShouldNotContain("<script>");
        mail.Html.ShouldContain("Xin chào");
        CountOf(mail.Html, "invite_token=").ShouldBe(2);
    }

    [Fact]
    public async Task InviteMail_NoLogTraceMetricOrDbScan_CarriesAddressTokenOrLinkOutsideRecipientEmail()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"secret-{Guid.NewGuid():N}@example.test";
        await SeedAccountAsync(email, "vi");
        var sender = new SpyEmailSender();
        using var logs = new CapturingLoggerProvider();

        var activityTexts = new List<string>();
        var activityListener = new ActivityListener
        {
            ShouldListenTo = static _ => true,
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = activity => CaptureActivity(activity, activityTexts),
            ActivityStopped = activity => CaptureActivity(activity, activityTexts),
        };
        ActivitySource.AddActivityListener(activityListener);

        var metricTexts = new List<(string Instrument, string Key, string? Value)>();
        var meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, meter) =>
            {
                if (instrument.Meter.Name == EvidgateTelemetry.MeterName)
                {
                    meter.EnableMeasurementEvents(instrument);
                }
            },
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            lock (metricTexts)
            {
                foreach (var tag in tags)
                {
                    metricTexts.Add((instrument.Name, tag.Key, tag.Value?.ToString()));
                }
            }
        });
        meterListener.Start();

        await using var factory = StartHost(org, sender, logs);
        using var client = factory.CreateClient();

        var (membershipId, token) = await CreateInviteAsync(client, org, email, "create-1");
        await RunInviteNotifyAsync(factory, org, membershipId, 1);
        (await RunNotificationSendsAsync(factory, org)).ShouldBe(1);
        sender.Sent.Count.ShouldBe(1);

        using var stagingClient = factory.CreateClient();
        using var staged = await StageInviteTokenAsync(stagingClient, token, Token);
        staged.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        meterListener.Dispose();
        activityListener.Dispose();

        var notificationWithoutRecipient = await TextOwnerAsync(
            """
            select coalesce(string_agg((to_jsonb(n) - 'recipient_email')::text, chr(10)), '')
              from public.notification n
             where n.org_id = @org
            """,
            ("org", org));
        var scans = new (string Label, string Sql)[]
        {
            ("notification minus recipient_email", notificationWithoutRecipient),
            ("public.outbox", await TextOwnerAsync(
                "select coalesce(string_agg(to_jsonb(o)::text, chr(10)), '') from public.outbox o where o.org_id = @org",
                ("org", org))),
            ("public.task", await TextOwnerAsync(
                "select coalesce(string_agg(to_jsonb(t)::text, chr(10)), '') from public.task t where t.org_id = @org",
                ("org", org))),
            ("public.audit_log", await TextOwnerAsync(
                "select coalesce(string_agg(to_jsonb(a)::text, chr(10)), '') from public.audit_log a where a.org_id = @org",
                ("org", org))),
            ("public.invite_mail_secret", await TextOwnerAsync(
                "select coalesce(string_agg(to_jsonb(s)::text, chr(10)), '') from public.invite_mail_secret s where s.org_id = @org",
                ("org", org))),
        };

        foreach (var (label, text) in scans)
        {
            text.ShouldNotContain(email, Case.Sensitive, $"{label} must not carry the full address");
            text.ShouldNotContain("evgi_", Case.Sensitive, $"{label} must not carry the token scheme");
            text.ShouldNotContain(token, Case.Sensitive, $"{label} must not carry the token");
            text.ShouldNotContain("invite_token=", Case.Sensitive, $"{label} must not carry the link");
        }

        (await ScalarOwnerAsync<string>(
            "select recipient_email from public.notification where org_id = @org and notification_key = @key",
            ("org", org), ("key", NotificationKey(membershipId, 1)))).ShouldBe(email);

        logs.Entries.ShouldNotBeEmpty();
        foreach (var entry in logs.Entries)
        {
            foreach (var text in entry.Texts)
            {
                text.ShouldNotContain(email, Case.Sensitive, $"log line leaked the address: {text}");
                text.ShouldNotContain("evgi_", Case.Sensitive, $"log line leaked the token scheme: {text}");
                text.ShouldNotContain(token, Case.Sensitive, $"log line leaked the token: {text}");
                text.ShouldNotContain("invite_token=", Case.Sensitive, $"log line leaked the link: {text}");
            }
        }

        foreach (var text in activityTexts)
        {
            text.ShouldNotContain(email, Case.Sensitive, $"trace carried the address: {text}");
            text.ShouldNotContain("evgi_", Case.Sensitive, $"trace carried the token scheme: {text}");
            text.ShouldNotContain(token, Case.Sensitive, $"trace carried the token: {text}");
            text.ShouldNotContain("invite_token=", Case.Sensitive, $"trace carried the link: {text}");
        }

        metricTexts.Any(m => m.Instrument == EvidgateTelemetry.NotificationSentMetricName)
            .ShouldBeTrue("the send task emitted its counter during the test");
        foreach (var (instrument, key, value) in metricTexts)
        {
            key.ShouldNotContain("@", Case.Sensitive, $"metric {instrument} label key");
            (value ?? string.Empty).ShouldNotContain(email, Case.Sensitive, $"metric {instrument} {key}");
            (value ?? string.Empty).ShouldNotContain("evgi_", Case.Sensitive, $"metric {instrument} {key}");
            (value ?? string.Empty).ShouldNotContain("invite_token=", Case.Sensitive, $"metric {instrument} {key}");
        }
    }

    private static void CaptureActivity(Activity activity, List<string> into)
    {
        lock (into)
        {
            into.Add(activity.DisplayName);
            into.Add(activity.OperationName);
            foreach (var tag in activity.TagObjects)
            {
                into.Add($"{tag.Key}={tag.Value}");
            }

            foreach (var baggage in activity.Baggage)
            {
                into.Add($"{baggage.Key}={baggage.Value}");
            }

            foreach (var item in activity.Events)
            {
                into.Add(item.Name);
                foreach (var tag in item.Tags)
                {
                    into.Add($"{tag.Key}={tag.Value}");
                }
            }
        }
    }

    private static int CountOf(string value, string fragment)
    {
        var count = 0;
        var position = 0;
        while ((position = value.IndexOf(fragment, position, StringComparison.Ordinal)) >= 0)
        {
            count++;
            position += fragment.Length;
        }

        return count;
    }
}
