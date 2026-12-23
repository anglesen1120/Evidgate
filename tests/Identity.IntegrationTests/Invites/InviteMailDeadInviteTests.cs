using System.Net;
using System.Text.Json;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Invites;

/// <summary>
/// A dead invite never mails a dead link: when the invite was revoked, accepted, lapsed or replaced by a resend
/// before the mail went out, the send path ends the notification <c>failed</c> with the link source's reason and
/// releases only that mint's sealed token.
/// </summary>
[Trait("Category", "Docker")]
public sealed class InviteMailDeadInviteTests : InviteMailTestBase
{
    public InviteMailDeadInviteTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    /// <summary>A revoked invite: no mail, the row fails <c>invite_revoked</c>, and the trigger already removed the secret.</summary>
    [Fact]
    public async Task InviteMail_RevokedInvite_NoMailFailedInviteRevoked()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";
        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null);
        using var client = factory.CreateClient();

        var (membershipId, _) = await CreateInviteAsync(client, org, email, "create-1");
        await RunInviteNotifyAsync(factory, org, membershipId, 1);

        using (var cancelled = await PostIdempotentAsync(
                   client,
                   $"/v1/orgs/{org}/memberships/{membershipId}/cancel-invite",
                   "cancel-1",
                   Token))
        {
            cancelled.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        (await SealedCountAsync(org, membershipId)).ShouldBe(0, "the membership trigger discards the sealed token on revoke");

        (await RunNotificationSendsAsync(factory, org)).ShouldBe(1);

        sender.Sent.ShouldBeEmpty();
        var notification = await SingleNotificationAsync(org, membershipId, 1);
        notification.GetProperty("state").GetString().ShouldBe("failed");
        notification.GetProperty("last_error_code").GetString().ShouldBe("invite_revoked");
        (await SealedCountAsync(org, membershipId)).ShouldBe(0);
    }

    /// <summary>An accepted invite: no mail, the row fails <c>invite_used</c>, and the secret is gone.</summary>
    [Fact]
    public async Task InviteMail_AcceptedInvite_NoMailFailedInviteUsed()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";
        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null);
        using var client = factory.CreateClient();

        var (membershipId, _) = await CreateInviteAsync(client, org, email, "create-1");
        await RunInviteNotifyAsync(factory, org, membershipId, 1);

        await Fixture.SeedAsync(
            "update public.membership set status = 'active' where id = @id and org_id = @org",
            [("id", membershipId), ("org", org)],
            Token);

        (await SealedCountAsync(org, membershipId)).ShouldBe(0, "the membership trigger discards the sealed token on accept");

        (await RunNotificationSendsAsync(factory, org)).ShouldBe(1);

        sender.Sent.ShouldBeEmpty();
        var notification = await SingleNotificationAsync(org, membershipId, 1);
        notification.GetProperty("state").GetString().ShouldBe("failed");
        notification.GetProperty("last_error_code").GetString().ShouldBe("invite_used");
        (await SealedCountAsync(org, membershipId)).ShouldBe(0);
    }

    /// <summary>
    /// A lapsed invite: no mail, the row fails <c>invite_expired</c>, and the send path releases the sealed token
    /// it could no longer mail.
    /// </summary>
    [Fact]
    public async Task InviteMail_ExpiredInvite_NoMailFailedInviteExpired()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";
        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null);
        using var client = factory.CreateClient();

        var (membershipId, _) = await CreateInviteAsync(client, org, email, "create-1");
        await RunInviteNotifyAsync(factory, org, membershipId, 1);

        await Fixture.SeedAsync(
            "update public.membership set invite_expires_at = now() - interval '1 hour' where id = @id and org_id = @org",
            [("id", membershipId), ("org", org)],
            Token);

        (await SealedCountAsync(org, membershipId)).ShouldBe(1, "the expiry update itself leaves the sealed row in place");

        (await RunNotificationSendsAsync(factory, org)).ShouldBe(1);

        sender.Sent.ShouldBeEmpty();
        var notification = await SingleNotificationAsync(org, membershipId, 1);
        notification.GetProperty("state").GetString().ShouldBe("failed");
        notification.GetProperty("last_error_code").GetString().ShouldBe("invite_expired");
        (await SealedCountAsync(org, membershipId)).ShouldBe(0, "the dead row's sealed token is released with the failure");
    }

    /// <summary>
    /// A resent invite: the first mint's notification fails <c>invite_superseded</c> without mailing, and its
    /// release must not touch the newer mint's sealed token; the new notification mails the new token.
    /// </summary>
    [Fact]
    public async Task InviteMail_ResentInvite_OldFailsSupersededAndNewMailSends()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";
        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null);
        using var client = factory.CreateClient();

        var (membershipId, firstToken) = await CreateInviteAsync(client, org, email, "create-1");
        await RunInviteNotifyAsync(factory, org, membershipId, 1);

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
        (await SealedCountAsync(org, membershipId)).ShouldBe(1, "the resend replaced the sealed row");
        (await SealedVersionAsync(org, membershipId)).ShouldBe(2);

        // The first mint's notification resolves against a secret row that now belongs to the resend.
        (await RunNotificationSendsAsync(factory, org)).ShouldBe(1);
        sender.Sent.ShouldBeEmpty();
        var stale = await SingleNotificationAsync(org, membershipId, 1);
        stale.GetProperty("state").GetString().ShouldBe("failed");
        stale.GetProperty("last_error_code").GetString().ShouldBe("invite_superseded");
        (await SealedVersionAsync(org, membershipId)).ShouldBe(2, "releasing the old mint must leave the new mint's secret");

        await RunInviteNotifyAsync(factory, org, membershipId, 2);
        (await RunNotificationSendsAsync(factory, org)).ShouldBe(1);
        sender.Sent.Count.ShouldBe(1);
        InviteTokenFromMail(sender.Sent[0]).ShouldBe(secondToken);

        var fresh = await SingleNotificationAsync(org, membershipId, 2);
        fresh.GetProperty("state").GetString().ShouldBe("sent");
        (await SealedCountAsync(org, membershipId)).ShouldBe(0);
    }

    /// <summary>A pending row that changes without a new mint (a role change bumps its version) still mails.</summary>
    [Fact]
    public async Task InviteMail_PendingRowChangedWithoutNewMint_StillSends()
    {
        var org = await Fixture.SeedOrgAsync(cancellationToken: Token);
        var email = $"invitee-{Guid.NewGuid():N}@example.test";
        var sender = new SpyEmailSender();
        await using var factory = StartHost(org, sender, logs: null);
        using var client = factory.CreateClient();

        var (membershipId, token) = await CreateInviteAsync(client, org, email, "create-1");
        await RunInviteNotifyAsync(factory, org, membershipId, 1);

        await Fixture.SeedAsync(
            "update public.membership set updated_at = updated_at where id = @id and org_id = @org",
            [("id", membershipId), ("org", org)],
            Token);

        (await RunNotificationSendsAsync(factory, org)).ShouldBe(1);

        sender.Sent.Count.ShouldBe(1);
        InviteTokenFromMail(sender.Sent[0]).ShouldBe(token);
        (await SingleNotificationAsync(org, membershipId, 1)).GetProperty("state").GetString().ShouldBe("sent");
    }

    private async Task<JsonElement> SingleNotificationAsync(Guid org, Guid membershipId, int inviteVersion) =>
        await NotificationAsync(org, membershipId, inviteVersion)
        ?? throw new InvalidOperationException("the notify handler wrote no notification row");
}
