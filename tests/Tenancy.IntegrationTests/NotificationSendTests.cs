using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Delivery;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// AC2 (the send runs with no scope or transaction open and the committed claim is visible before the call),
/// AC3 (a replay after sent does not call again; a crash after the provider accepted re-sends the same key),
/// AC5 (mail off defers and leaves the row alone; switching on sends fresh mail and expires stale mail) and
/// AC8 (no token, link or address reaches logs or stored payload/parameter columns).
/// </summary>
[Trait("Category", "Docker")]
public sealed class NotificationSendTests(PostgresTenancyFixture fixture)
{
    private const string Token = "evgi_TESTTOKEN123_";
    private const string Link = "https://app.evidgate.test/invite#invite_token=" + Token;
    private const string Address = "secret.person@example.test";

    [Fact]
    public async Task Send_RunsWithNoAmbientScopeOrTransaction_AndClaimIsCommittedBeforeTheCall()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        var source = new FakeNotificationLinkSource();
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: true, linkSource: source);
        var org = await world.SeedOrganizationAsync();
        var membership = Guid.CreateVersion7();
        var id = await world.EnqueueAndGetIdAsync(org, InviteRequest("invite:ac2", "invitee@example.test", membership));

        var accessor = world.Provider.GetRequiredService<ITenantScopeAccessor>();
        var observedState = string.Empty;
        var observedAttempts = 0L;
        var idleInTransaction = -1L;
        string? observedKey = null;
        world.Sender.Callback = async (message, idempotencyKey, cancellationToken) =>
        {
            accessor.Current.ShouldBeNull("the provider call has no ambient ITenantScope");
            var committed = (await world.ReadAsync(id))!;
            observedState = committed.State;
            observedAttempts = committed.Attempts;
            observedKey = idempotencyKey;
            idleInTransaction = await fixture.ScalarAsync<long>(
                database,
                "select count(*) from pg_stat_activity where datname = current_database() and usename = 'evidgate_app' and state = 'idle in transaction'");
            message.Recipient.ShouldBe("invitee@example.test");
            message.Subject.ShouldNotBeNullOrWhiteSpace();
            message.Text.ShouldNotBeNullOrWhiteSpace();
            message.Html.ShouldNotBeNullOrWhiteSpace();
            return new EmailSendResult(EmailSendOutcome.Sent, ProviderMessageId: "msg_1");
        };

        await world.RunSendAsync(org, id);

        observedState.ShouldBe("sending");
        observedAttempts.ShouldBe(1);
        idleInTransaction.ShouldBe(0, "no transaction is open on any app connection while the provider runs");
        observedKey.ShouldBe(id.ToString("D"));

        var row = (await world.ReadAsync(id))!;
        row.State.ShouldBe("sent");
        row.Attempts.ShouldBe(1);
        row.ProviderMessageId.ShouldBe("msg_1");
        row.SentAt.ShouldBe(world.Clock.GetUtcNow());
        row.RecipientEmail.ShouldBe("invitee@example.test");
        world.Sender.Sends.Count.ShouldBe(1);
        source.ResolveCalls.ShouldBe(1);
        source.ReleaseCalls.ShouldBe(1);
        source.Released.Single()["membership_id"].ShouldBe(membership.ToString("D"));
    }

    [Fact]
    public async Task Send_TwiceAfterSent_MakesNoSecondCallAndDoesNotThrow()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        var source = new FakeNotificationLinkSource();
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: true, linkSource: source);
        var org = await world.SeedOrganizationAsync();
        var id = await world.EnqueueAndGetIdAsync(org, InviteRequest("invite:replay", "invitee@example.test", Guid.CreateVersion7()));

        await world.RunSendAsync(org, id);
        await world.RunSendAsync(org, id);

        world.Sender.Sends.Count.ShouldBe(1);
        source.ResolveCalls.ShouldBe(1);
        source.ReleaseCalls.ShouldBe(1);
        var row = (await world.ReadAsync(id))!;
        row.State.ShouldBe("sent");
        row.Attempts.ShouldBe(1);
    }

    [Fact]
    public async Task Send_CrashAfterProviderAccepted_LeavesSendingAndReplaysTheSameIdempotencyKey()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        var source = new FakeNotificationLinkSource();
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: true, linkSource: source);
        var org = await world.SeedOrganizationAsync();
        var id = await world.EnqueueAndGetIdAsync(org, InviteRequest("invite:crash", "invitee@example.test", Guid.CreateVersion7()));

        world.Sender.Callback = (_, _, _) =>
            throw new InvalidOperationException("simulated crash after the provider accepted the message");
        await Should.ThrowAsync<InvalidOperationException>(() => world.RunSendAsync(org, id));

        var stranded = (await world.ReadAsync(id))!;
        stranded.State.ShouldBe("sending");
        stranded.Attempts.ShouldBe(1);
        stranded.ProviderMessageId.ShouldBeNull();
        stranded.SentAt.ShouldBeNull();
        source.ReleaseCalls.ShouldBe(0, "a non-terminal row keeps its link secret for the replay");

        world.Sender.Callback = null;
        world.Sender.Next = new EmailSendResult(EmailSendOutcome.Sent, ProviderMessageId: "msg_replay");
        await world.RunSendAsync(org, id);

        world.Sender.Sends.Count.ShouldBe(2);
        world.Sender.Sends[0].IdempotencyKey.ShouldBe(id.ToString("D"));
        world.Sender.Sends[1].IdempotencyKey.ShouldBe(id.ToString("D"));
        var row = (await world.ReadAsync(id))!;
        row.State.ShouldBe("sent");
        row.Attempts.ShouldBe(2);
        row.ProviderMessageId.ShouldBe("msg_replay");
        source.ReleaseCalls.ShouldBe(1);
    }

    [Fact]
    public async Task MailOff_DefersAndLeavesRowsUntouched_ThenOnSendsFreshAndExpiresStale()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        var source = new FakeNotificationLinkSource();
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: false, linkSource: source);
        var org = await world.SeedOrganizationAsync();
        var freshId = await world.EnqueueAndGetIdAsync(org, InviteRequest("invite:fresh", "fresh@example.test", Guid.CreateVersion7()));
        var staleId = await world.EnqueueAndGetIdAsync(
            org,
            InviteRequest(
                "invite:stale",
                "stale@example.test",
                Guid.CreateVersion7(),
                world.Clock.GetUtcNow().AddMinutes(-1)));

        var freshDeferred = await Should.ThrowAsync<TaskDeferredException>(() => world.RunSendAsync(org, freshId));
        freshDeferred.Delay.ShouldBe(NotificationSendHandler.DeferWhileUseful);
        var staleDeferred = await Should.ThrowAsync<TaskDeferredException>(() => world.RunSendAsync(org, staleId));
        staleDeferred.Delay.ShouldBe(NotificationSendHandler.DeferWhenStale);

        foreach (var id in new[] { freshId, staleId })
        {
            var untouched = (await world.ReadAsync(id))!;
            untouched.State.ShouldBe("pending");
            untouched.Attempts.ShouldBe(0);
            untouched.LastErrorCode.ShouldBeNull();
            untouched.ProviderMessageId.ShouldBeNull();
            untouched.SentAt.ShouldBeNull();
        }

        world.Sender.Sends.ShouldBeEmpty();
        source.ResolveCalls.ShouldBe(0);
        source.ReleaseCalls.ShouldBe(0);

        world.Settings.EmailEnabled = true;
        await world.RunSendAsync(org, freshId);
        var sent = (await world.ReadAsync(freshId))!;
        sent.State.ShouldBe("sent");
        sent.Attempts.ShouldBe(1);
        world.Sender.Sends.Count.ShouldBe(1);

        await world.RunSendAsync(org, staleId);
        var expired = (await world.ReadAsync(staleId))!;
        expired.State.ShouldBe("failed");
        expired.LastErrorCode.ShouldBe("expired_before_send");
        expired.ProviderMessageId.ShouldBeNull();
        expired.Attempts.ShouldBe(0);
        world.Sender.Sends.Count.ShouldBe(1, "expired mail never reaches the provider");
        source.ReleaseCalls.ShouldBe(2);
    }

    [Fact]
    public async Task Send_RowThatCannotBeRendered_EndsFailedWithNoCall()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        await using var world = NotificationTestWorld.Start(fixture, dedicated.Name);
        var org = await world.SeedOrganizationAsync();
        var id = Guid.CreateVersion7();
        var now = world.Clock.GetUtcNow();
        // The table allows params without the organization name the template prints.
        await world.SeedNotificationAsync(org, id, "pending", now, now, parameters: "{}");

        await world.RunSendAsync(org, id);

        var row = (await world.ReadAsync(id))!;
        row.State.ShouldBe("failed");
        row.LastErrorCode.ShouldBe("render_failed");
        world.Sender.Sends.ShouldBeEmpty();
    }

    [Fact]
    public async Task Send_CapturedLogsAndStoredParameterOutboxTaskPayloadsCarryNoTokenLinkOrAddress()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        var source = new FakeNotificationLinkSource();
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: true, linkSource: source);
        var org = await world.SeedOrganizationAsync();
        var id = await world.EnqueueAndGetIdAsync(org, InviteRequest("invite:leak", Address, Guid.CreateVersion7()));

        await world.RunSendAsync(org, id);

        var paramsJson = await fixture.ColumnAsync<string>(
            database,
            "select params::text from public.notification");
        var outboxPayloads = await fixture.ColumnAsync<string>(
            database,
            "select payload::text from public.outbox");
        var taskPayloads = await fixture.ColumnAsync<string>(
            database,
            "select payload::text from public.task");
        var logs = world.Logs.Entries.SelectMany(entry => entry.Texts).ToArray();
        logs.ShouldNotBeEmpty("the handler emits its own fixed-field log line");

        var stored = paramsJson.Concat(outboxPayloads).Concat(taskPayloads).Concat(logs).ToArray();
        foreach (var value in stored)
        {
            value.ShouldNotContain(Token);
            value.ShouldNotContain(Link);
            value.ShouldNotContain(Address);
        }

        var recipientHits = await fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.notification where recipient_email = '{Address}'");
        recipientHits.ShouldBe(1, "the address lives only in notification.recipient_email");
        outboxPayloads.Count.ShouldBe(1);
        world.Sender.Sends.Single().Message.Recipient.ShouldBe(Address);
    }

    [Fact]
    public async Task Send_SuppressedAddress_EndsSuppressedWithNoCallAndReleasesLink()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var source = new FakeNotificationLinkSource();
        await using var world = NotificationTestWorld.Start(fixture, dedicated.Name, emailEnabled: true, linkSource: source);
        var org = await world.SeedOrganizationAsync();
        var membership = Guid.CreateVersion7();
        const string address = "suppressed.person@example.test";
        await world.SuppressAddressAsync(address);
        var id = await world.EnqueueAndGetIdAsync(org, InviteRequest("invite:suppressed", address, membership));

        await world.RunSendAsync(org, id);

        var row = (await world.ReadAsync(id))!;
        row.State.ShouldBe("suppressed");
        row.LastErrorCode.ShouldBe(NotificationSendHandler.AddressSuppressedCode);
        row.Attempts.ShouldBe(0);
        world.Sender.Sends.ShouldBeEmpty();
        source.ResolveCalls.ShouldBe(0);
        source.ReleaseCalls.ShouldBe(1);
        source.Released.Single()["membership_id"].ShouldBe(membership.ToString("D"));
    }

    [Fact]
    public async Task Send_QuotaOptedOut_SuppressesOnlyQuotaWarnings()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var source = new FakeNotificationLinkSource();
        await using var world = NotificationTestWorld.Start(fixture, dedicated.Name, emailEnabled: true, linkSource: source);
        var org = await world.SeedOrganizationAsync();
        await world.SetPreferenceAsync(org, enabled: false);
        var quota = await world.EnqueueAndGetIdAsync(org, QuotaRequest("quota:opted-out", "quota@example.test"));
        var invite = await world.EnqueueAndGetIdAsync(
            org,
            InviteRequest("invite:still-sent", "invitee@example.test", Guid.CreateVersion7()));
        var grant = await world.EnqueueAndGetIdAsync(org, SupportGrantRequest("grant:still-sent", "grantee@example.test"));

        await world.RunSendAsync(org, quota);
        await world.RunSendAsync(org, invite);
        await world.RunSendAsync(org, grant);

        var quotaRow = (await world.ReadAsync(quota))!;
        quotaRow.State.ShouldBe("suppressed");
        quotaRow.LastErrorCode.ShouldBe(NotificationSendHandler.CategoryOptedOutCode);
        (await world.ReadAsync(invite))!.State.ShouldBe("sent");
        (await world.ReadAsync(grant))!.State.ShouldBe("sent");
        world.Sender.Sends.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Send_WithoutSuppressionPepper_DefersLikeMailOff()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var source = new FakeNotificationLinkSource();
        await using var world = NotificationTestWorld.Start(
            fixture,
            dedicated.Name,
            emailEnabled: true,
            linkSource: source,
            pepper: null);
        var org = await world.SeedOrganizationAsync();
        var id = await world.EnqueueAndGetIdAsync(org, InviteRequest("invite:no-pepper", "invitee@example.test", Guid.CreateVersion7()));

        var deferred = await Should.ThrowAsync<TaskDeferredException>(() => world.RunSendAsync(org, id));

        deferred.Delay.ShouldBe(NotificationSendHandler.DeferWhileUseful);
        var row = (await world.ReadAsync(id))!;
        row.State.ShouldBe("pending");
        row.Attempts.ShouldBe(0);
        world.Sender.Sends.ShouldBeEmpty();
        source.ResolveCalls.ShouldBe(0);
    }

    internal static NotificationRequest QuotaRequest(string key, string recipient) =>
        new(
            key,
            NotificationTemplates.QuotaWarning,
            recipient,
            "en",
            new Dictionary<string, string>
            {
                [NotificationParameters.OrganizationName] = "Acme",
                [NotificationParameters.Metric] = "runs",
                [NotificationParameters.UsedPercent] = "80",
                [NotificationParameters.Period] = "2026-12",
            });

    private static NotificationRequest SupportGrantRequest(string key, string recipient) =>
        new(
            key,
            NotificationTemplates.SupportGrant,
            recipient,
            "en",
            new Dictionary<string, string>
            {
                [NotificationParameters.OrganizationName] = "Acme",
                [NotificationParameters.ExpiresAt] = "2026-12-24T12:00:00Z",
            });

    private static NotificationRequest InviteRequest(
        string key,
        string recipient,
        Guid membership,
        DateTimeOffset? usefulUntil = null) =>
        new(
            key,
            NotificationTemplates.Invite,
            recipient,
            "en",
            new Dictionary<string, string>
            {
                [NotificationParameters.OrganizationName] = "Acme",
                [NotificationParameters.ExpiresAt] = "2026-12-24T12:00:00Z",
                [NotificationParameters.MembershipId] = membership.ToString("D"),
                [NotificationParameters.InviteVersion] = "1",
            },
            usefulUntil);
}
