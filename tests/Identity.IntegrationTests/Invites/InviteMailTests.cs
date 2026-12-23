using System.Net;
using System.Text.Json;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Invites;

/// <summary>
/// The invite mail end to end: one invite becomes one notification row and one mail to the
/// invited address in the recipient's language, whose link is built at send time from the sealed secret and
/// stages on <c>POST /v1/auth/invite-token</c>. Mail is off by default, so nothing is sealed while the switch
/// is off; a replayed notify writes no second row; and no place the platform persists or logs carries the token.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class InviteMailTests : InviteMailTestBase
{
    public InviteMailTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    /// <summary>
    /// An invitee who already has an account in Vietnamese receives exactly one mail in Vietnamese,
    /// its link carries the minted token, and that token stages on the pre-tenant invite-token route.
    /// </summary>
    [Fact]
    public async Task InviteMail_ToExistingVietnameseAccount_OneMailWhoseLinkStages()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";
        await SeedAccountAsync(email, "vi");

        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null);
        using var client = factory.CreateClient();

        var (membershipId, token) = await CreateInviteAsync(client, org, email, "create-1");

        (await SealedCountAsync(org, membershipId)).ShouldBe(1, "mail is on, so the mint sealed its token");
        (await SealedVersionAsync(org, membershipId)).ShouldBe(1);

        await RunInviteNotifyAsync(factory, org, membershipId, 1);

        var pending = await SingleNotificationAsync(org, membershipId, 1);
        pending.GetProperty("state").GetString().ShouldBe("pending");
        pending.GetProperty("template").GetString().ShouldBe(NotificationTemplates.Invite);
        pending.GetProperty("locale").GetString().ShouldBe("vi", "the existing account's preferred language wins");
        pending.GetProperty("recipient_email").GetString().ShouldBe(email);

        var parameters = pending.GetProperty("params");
        parameters.GetProperty(NotificationParameters.OrganizationName).GetString()
            .ShouldBe(await OrganizationNameAsync(org));
        parameters.GetProperty(NotificationParameters.MembershipId).GetString().ShouldBe(membershipId.ToString("D"));
        parameters.GetProperty(NotificationParameters.InviteVersion).GetString().ShouldBe("1");
        parameters.GetProperty(NotificationParameters.ExpiresAt).GetString().ShouldNotBeNullOrWhiteSpace();

        (await RunNotificationSendsAsync(factory, org)).ShouldBe(1);
        sender.Sent.Count.ShouldBe(1, "exactly one provider call for one invite");
        sender.Sent[0].Recipient.ShouldBe(email);
        sender.Sent[0].Subject.ShouldContain("Lời mời", Case.Insensitive, "the body is written in Vietnamese");
        sender.Sent[0].Text.ShouldContain("Xin chào");
        sender.Sent[0].Text.ShouldNotContain("You have been invited");

        var linkToken = InviteTokenFromMail(sender.Sent[0]);
        linkToken.ShouldBe(token, "the link is rendered from the sealed token the mint produced");

        (await SingleNotificationAsync(org, membershipId, 1)).GetProperty("state").GetString().ShouldBe("sent");
        (await SealedCountAsync(org, membershipId)).ShouldBe(0, "the sealed row is released once the mail ends");

        using var stagingClient = factory.CreateClient();
        using var staged = await StageInviteTokenAsync(stagingClient, linkToken!, Token);
        staged.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    /// <summary>
    /// An invitee with no account (or no preferred language) receives the English template.
    /// </summary>
    [Fact]
    public async Task InviteMail_WithoutAccount_FallsBackToEnglish()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";

        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null);
        using var client = factory.CreateClient();

        var (membershipId, token) = await CreateInviteAsync(client, org, email, "create-1");

        await RunInviteNotifyAsync(factory, org, membershipId, 1);
        (await SingleNotificationAsync(org, membershipId, 1)).GetProperty("locale").GetString().ShouldBe("en");

        (await RunNotificationSendsAsync(factory, org)).ShouldBe(1);
        sender.Sent.Count.ShouldBe(1);
        sender.Sent[0].Subject.ShouldContain("Invitation to join", Case.Insensitive, "the fallback language is English");
        sender.Sent[0].Text.ShouldContain("Hello");
        InviteTokenFromMail(sender.Sent[0]).ShouldBe(token);
        (await SingleNotificationAsync(org, membershipId, 1)).GetProperty("state").GetString().ShouldBe("sent");
    }

    /// <summary>
    /// Replaying the same <c>identity.invite.notify</c> task leaves one notification row and one send.
    /// </summary>
    [Fact]
    public async Task InviteMail_ReplayedNotify_WritesOneRowAndOneMail()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";

        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null);
        using var client = factory.CreateClient();

        var (membershipId, _) = await CreateInviteAsync(client, org, email, "create-1");

        await RunInviteNotifyAsync(factory, org, membershipId, 1);
        await RunInviteNotifyAsync(factory, org, membershipId, 1);

        var key = NotificationKey(membershipId, 1);
        (await ScalarOwnerAsync<long>(
            "select count(*) from public.notification where org_id = @org and notification_key = @key",
            ("org", org), ("key", key))).ShouldBe(1, "the request key is the row's identity; a replay changes nothing");
        (await RunNotificationSendsAsync(factory, org)).ShouldBe(1, "one notification means one send task");
        sender.Sent.Count.ShouldBe(1);
        (await SingleNotificationAsync(org, membershipId, 1)).GetProperty("state").GetString().ShouldBe("sent");
    }

    /// <summary>
    /// Mail is off by default: creating an invite stores no sealed token at all, and the row carries the
    /// token only to the calling admin (who still receives it once).
    /// </summary>
    [Fact]
    public async Task InviteMail_WithMailOff_StoresNoSealedToken()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";

        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null, emailEnabled: false);
        using var client = factory.CreateClient();

        var (membershipId, token) = await CreateInviteAsync(client, org, email, "create-1");

        string.IsNullOrWhiteSpace(token).ShouldBeFalse();
        (await SealedCountAsync(org, membershipId)).ShouldBe(0, "while mail is off no sealed secret is stored");
        (await ScalarOwnerAsync<long>(
            "select count(*) from public.invite_mail_secret where org_id = @org",
            ("org", org))).ShouldBe(0);
    }

    /// <summary>
    /// After the whole happy path, no outbox, task, notification or audit row and no captured log line
    /// holds the token (<c>evgi_</c>) or its secret.
    /// </summary>
    [Fact]
    public async Task InviteMail_TokenNeverReachesOutboxTaskNotificationAuditOrLogs()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";

        var sender = new SpyEmailSender();
        using var logs = new CapturingLoggerProvider();
        await using var factory = StartHost(org, sender, logs);
        using var client = factory.CreateClient();

        var (membershipId, token) = await CreateInviteAsync(client, org, email, "create-1");
        await RunInviteNotifyAsync(factory, org, membershipId, 1);
        (await RunNotificationSendsAsync(factory, org)).ShouldBe(1);
        sender.Sent.Count.ShouldBe(1);

        using var stagingClient = factory.CreateClient();
        using var staged = await StageInviteTokenAsync(stagingClient, token, Token);
        staged.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var scans = new (string Table, string Sql)[]
        {
            ("public.outbox", "select coalesce(string_agg(to_jsonb(o)::text, chr(10)), '') from public.outbox o where o.org_id = @org"),
            ("public.task", "select coalesce(string_agg(to_jsonb(t)::text, chr(10)), '') from public.task t where t.org_id = @org"),
            ("public.notification", "select coalesce(string_agg(to_jsonb(n)::text, chr(10)), '') from public.notification n where n.org_id = @org"),
            ("public.audit_log", "select coalesce(string_agg(to_jsonb(a)::text, chr(10)), '') from public.audit_log a where a.org_id = @org"),
        };

        foreach (var (table, sql) in scans)
        {
            var text = await TextOwnerAsync(sql, ("org", org));
            text.Contains("evgi_", StringComparison.Ordinal).ShouldBeFalse($"{table} must not hold the invite token");
            text.Contains(token, StringComparison.Ordinal).ShouldBeFalse($"{table} must not hold the full token");
            text.Contains("invite_token", StringComparison.Ordinal).ShouldBeFalse($"{table} must not hold an invite link");
        }

        // The scan is not vacuous: the run wrote the notification, the outbox rows and the audit entry.
        (await ScalarOwnerAsync<long>(
            "select count(*) from public.notification where org_id = @org",
            ("org", org))).ShouldBe(1);
        (await ScalarOwnerAsync<long>(
            "select count(*) from public.outbox where org_id = @org",
            ("org", org))).ShouldBeGreaterThan(1);
        (await ScalarOwnerAsync<long>(
            "select count(*) from public.audit_log where org_id = @org and action = 'membership.invite'",
            ("org", org))).ShouldBe(1);

        logs.Entries.ShouldNotBeEmpty("the host logged its requests and the task handlers ran under the same provider");

        foreach (var entry in logs.Entries)
        {
            foreach (var text in entry.Texts)
            {
                text.Contains("evgi_", StringComparison.Ordinal).ShouldBeFalse($"log line leaked the token scheme: {text}");
                text.Contains(token, StringComparison.Ordinal).ShouldBeFalse($"log line leaked the token: {text}");
            }
        }
    }

    private async Task<JsonElement> SingleNotificationAsync(Guid org, Guid membershipId, int inviteVersion) =>
        await NotificationAsync(org, membershipId, inviteVersion)
        ?? throw new InvalidOperationException("the notify handler wrote no notification row");

}
