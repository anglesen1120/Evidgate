using System.Diagnostics.Metrics;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Delivery;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Boundaries of the outbound email channel: same key across two orgs, the
/// exact expiry boundary and deferral past expiry, the default 24 h lifetime, Retry-After at/over/under the bound,
/// a cross-tenant send, terminal rows in every terminal state, and the closed metric labels.
/// </summary>
[Trait("Category", "Docker")]
public sealed class NotificationBoundaryTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task Enqueue_SameKeyInTwoOrgs_OneRowEach()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var orgA = await world.SeedOrganizationAsync("Org A");
        var orgB = await world.SeedOrganizationAsync("Org B");
        var request = SupportRequest("support:shared-key");

        var idA = await world.EnqueueAndGetIdAsync(orgA, request);
        var idB = await world.EnqueueAndGetIdAsync(orgB, request);

        idA.ShouldNotBe(idB);
        (await fixture.ScalarAsync<long>(database, $"select count(*) from public.notification where org_id = '{orgA}'"))
            .ShouldBe(1);
        (await fixture.ScalarAsync<long>(database, $"select count(*) from public.notification where org_id = '{orgB}'"))
            .ShouldBe(1);
        (await fixture.ScalarAsync<long>(
                database,
                $"select count(*) from public.outbox where org_id = '{orgA}' and task_type = 'notification.send'"))
            .ShouldBe(1);
        (await fixture.ScalarAsync<long>(
                database,
                $"select count(*) from public.outbox where org_id = '{orgB}' and task_type = 'notification.send'"))
            .ShouldBe(1);
    }

    [Fact]
    public async Task ExpiresAt_EqualNow_FailsExpiredBeforeSend_NoProviderCall()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        var source = new FakeNotificationLinkSource();
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: true, linkSource: source);
        var org = await world.SeedOrganizationAsync();
        var id = await world.EnqueueAndGetIdAsync(
            org,
            InviteRequest("invite:exact-expiry", "exact@example.test", Guid.CreateVersion7(), world.Clock.GetUtcNow()));

        await world.RunSendAsync(org, id);

        var row = (await world.ReadAsync(id))!;
        row.State.ShouldBe("failed");
        row.LastErrorCode.ShouldBe("expired_before_send");
        row.Attempts.ShouldBe(0);
        world.Sender.Sends.ShouldBeEmpty();
        source.ResolveCalls.ShouldBe(0);
        source.ReleaseCalls.ShouldBe(1);

        await Should.NotThrowAsync(() => world.RunSendAsync(org, id));
        row = (await world.ReadAsync(id))!;
        row.State.ShouldBe("failed");
        source.ReleaseCalls.ShouldBe(1);
        world.Sender.Sends.ShouldBeEmpty();
    }

    [Fact]
    public async Task MailOff_RowExpiresWhileDeferred_ThenMailOn_FailsExpiredBeforeSend()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        var source = new FakeNotificationLinkSource();
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: false, linkSource: source);
        var org = await world.SeedOrganizationAsync();
        var id = await world.EnqueueAndGetIdAsync(
            org,
            InviteRequest(
                "invite:expires-while-off",
                "later@example.test",
                Guid.CreateVersion7(),
                world.Clock.GetUtcNow().AddMinutes(5)));

        var deferred = await Should.ThrowAsync<TaskDeferredException>(() => world.RunSendAsync(org, id));
        deferred.Delay.ShouldBe(NotificationSendHandler.DeferWhileUseful);

        world.Clock.Advance(TimeSpan.FromMinutes(6));
        var stale = await Should.ThrowAsync<TaskDeferredException>(() => world.RunSendAsync(org, id));
        stale.Delay.ShouldBe(NotificationSendHandler.DeferWhenStale);
        (await world.ReadAsync(id))!.State.ShouldBe("pending");

        world.Settings.EmailEnabled = true;
        await world.RunSendAsync(org, id);

        var row = (await world.ReadAsync(id))!;
        row.State.ShouldBe("failed");
        row.LastErrorCode.ShouldBe("expired_before_send");
        row.Attempts.ShouldBe(0);
        world.Sender.Sends.ShouldBeEmpty();
        source.ResolveCalls.ShouldBe(0);
        source.ReleaseCalls.ShouldBe(1);
    }

    [Fact]
    public async Task Enqueue_WithoutUsefulUntil_DefaultsToTwentyFourHours()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var org = await world.SeedOrganizationAsync();

        var id = await world.EnqueueAndGetIdAsync(org, SupportRequest("support:default-ttl"));

        var row = (await world.ReadAsync(id))!;
        row.ExpiresAt.ShouldBe(world.Clock.GetUtcNow().AddHours(24));
    }

    [Fact]
    public async Task Retryable_RetryAfter_AtCapNegativeAndOverCap_AreBounded()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: true);
        var org = await world.SeedOrganizationAsync();

        var cases = new (string Recipient, TimeSpan RetryAfter, TimeSpan Expected)[]
        {
            ("exact-cap@example.test", TimeSpan.FromHours(1), TimeSpan.FromHours(1)),
            ("negative@example.test", TimeSpan.FromMinutes(-5), TimeSpan.Zero),
            ("over-cap@example.test", TimeSpan.FromHours(48), TimeSpan.FromHours(1)),
        };
        world.Sender.Callback = (message, _, _) =>
        {
            var retryAfter = cases.Single(c => c.Recipient == message.Recipient).RetryAfter;
            return Task.FromResult(new EmailSendResult(
                EmailSendOutcome.Retryable,
                ErrorCode: "provider_busy",
                RetryAfter: retryAfter));
        };

        foreach (var (recipient, _, expected) in cases)
        {
            var id = await world.EnqueueAndGetIdAsync(org, SupportRequest("support:ra-" + recipient, recipient));
            var error = await Should.ThrowAsync<TaskRetryException>(() => world.RunSendAsync(org, id));

            error.Message.ShouldBe("provider_busy");
            error.MinimumDelay.ShouldBe(expected, recipient);
            var row = (await world.ReadAsync(id))!;
            row.State.ShouldBe("pending");
            row.Attempts.ShouldBe(1);
            row.LastErrorCode.ShouldBe("provider_busy");
        }

        world.Sender.Sends.Count.ShouldBe(cases.Length);
    }

    [Fact]
    public async Task Send_FromAnotherOrg_CannotClaimOrSendTheRow()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: true);
        var orgA = await world.SeedOrganizationAsync("Org A");
        var orgB = await world.SeedOrganizationAsync("Org B");
        var membership = await world.SeedMembershipAsync(orgA);
        await world.SeedSealedInviteAsync(orgA, membership, "sealed-blob", world.Clock.GetUtcNow());
        var id = await world.EnqueueAndGetIdAsync(orgA, SupportRequest("support:cross-tenant"));

        await using (var other = await TenantScope.BeginAsync(fixture.AppConnectionString(database), orgB))
        {
            (await other.ExecuteAsync(
                    "update public.notification set last_error_code = 'tampered' where id = @id",
                    ("id", id)))
                .ShouldBe(0, "another tenant cannot update the notification");
            (await other.ExecuteAsync(
                    "delete from public.invite_mail_secret where membership_id = @membership",
                    ("membership", membership)))
                .ShouldBe(0, "another tenant cannot delete the sealed invite");
            (await other.ScalarAsync<long>(
                    "select count(*)::bigint from public.notification where id = @id",
                    ("id", id)))
                .ShouldBe(0, "another tenant cannot read the notification");
        }

        await Should.NotThrowAsync(() => world.RunSendAsync(orgB, id));
        (await fixture.ScalarAsync<long>(
                database,
                $"select count(*) from public.invite_mail_secret where org_id = '{orgA}'"))
            .ShouldBe(1, "the sealed invite is untouched after the other tenant's attempt");

        world.Sender.Sends.ShouldBeEmpty();
        var untouched = (await world.ReadAsync(id))!;
        untouched.State.ShouldBe("pending");
        untouched.Attempts.ShouldBe(0);
        untouched.LastErrorCode.ShouldBeNull();

        await world.RunSendAsync(orgA, id);

        world.Sender.Sends.Count.ShouldBe(1);
        (await world.ReadAsync(id))!.State.ShouldBe("sent");
    }

    [Fact]
    public async Task AppRole_CannotChangeSentOrDeadLetterTerminalRow()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var org = await world.SeedOrganizationAsync();
        var now = DateTimeOffset.UtcNow;

        foreach (var state in new[] { "sent", "dead_letter" })
        {
            var id = Guid.CreateVersion7();
            await world.SeedNotificationAsync(org, id, state, now.AddHours(-2), now.AddHours(-1));

            foreach (var sql in new[]
                     {
                         "update public.notification set last_error_code = 'tampered' where id = @id",
                         "update public.notification set attempts = attempts + 1 where id = @id",
                         "update public.notification set state = 'failed', last_error_code = 'tampered' where id = @id",
                     })
            {
                var error = await RejectedAsync(database, org, sql, ("id", id));
                error.SqlState.ShouldBe("23514", $"{state}: {sql}");
                error.MessageText.ShouldContain("notification_terminal", Case.Sensitive, $"{state}: {sql}");
            }

            var row = (await world.ReadAsync(id))!;
            row.State.ShouldBe(state);
            row.Attempts.ShouldBe(0);
            row.LastErrorCode.ShouldBeNull();
        }
    }

    [Fact]
    public async Task Send_QuotaWarning_MetricLabelsStayClosedAndCarryNoAddress()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: true);
        var org = await world.SeedOrganizationAsync();
        var address = $"metric-probe-{Guid.NewGuid():N}@example.test";

        var measurements = new List<(string Instrument, string Key, string? Value)>();
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meter) =>
            {
                if (instrument.Meter.Name == EvidgateTelemetry.MeterName)
                {
                    meter.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            lock (measurements)
            {
                foreach (var tag in tags)
                {
                    measurements.Add((instrument.Name, tag.Key, tag.Value?.ToString()));
                }
            }
        });
        listener.Start();

        var request = new NotificationRequest(
            "quota:metric-labels",
            NotificationTemplates.QuotaWarning,
            address,
            "en",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [NotificationParameters.OrganizationName] = "Acme",
                [NotificationParameters.Metric] = "ingest",
                [NotificationParameters.UsedPercent] = "80",
                [NotificationParameters.Period] = "2026-12",
            });
        var id = await world.EnqueueAndGetIdAsync(org, request);

        await world.RunSendAsync(org, id);
        listener.Dispose();

        var sentLabels = measurements
            .Where(m => m.Instrument == EvidgateTelemetry.NotificationSentMetricName)
            .ToList();
        sentLabels.Any(m => m.Key == "template" && m.Value == "quota_warning").ShouldBeTrue("the send emitted its counter");
        sentLabels.Any(m => m.Key == "result" && m.Value == "sent").ShouldBeTrue("the outcome label is closed");
        sentLabels.Select(m => m.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()
            .ShouldBe(["result", "template"]);
        foreach (var (_, key, value) in sentLabels)
        {
            key.ShouldNotContain("@");
            (value ?? string.Empty).ShouldNotContain(address);
            (value ?? string.Empty).ShouldNotContain("evgi_");
            (value ?? string.Empty).ShouldNotContain("invite_token");
        }

        var logs = world.Logs.Entries.SelectMany(entry => entry.Texts).ToArray();
        logs.ShouldNotBeEmpty();
        logs.Any(text => text.Contains("example.test", StringComparison.Ordinal))
            .ShouldBeTrue("the log carries the recipient domain");
        foreach (var text in logs)
        {
            text.ShouldNotContain(address);
            text.ShouldNotContain("invite_token");
        }
    }

    private async Task<PostgresException> RejectedAsync(
        string database,
        Guid org,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        // Each rejected statement aborts its transaction, so every case gets a fresh app-role scope.
        await using var scope = await TenantScope.BeginAsync(fixture.AppConnectionString(database), org).ConfigureAwait(false);
        return await scope.CaptureErrorAsync(sql, parameters).ConfigureAwait(false);
    }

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
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [NotificationParameters.OrganizationName] = "Acme",
                [NotificationParameters.ExpiresAt] = "2026-12-24T12:00:00Z",
                [NotificationParameters.MembershipId] = membership.ToString("D"),
                [NotificationParameters.InviteVersion] = "1",
            },
            usefulUntil);

    private static NotificationRequest SupportRequest(
        string key,
        string recipient = "ops@example.test",
        DateTimeOffset? usefulUntil = null) =>
        new(
            key,
            NotificationTemplates.SupportGrant,
            recipient,
            "en",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [NotificationParameters.OrganizationName] = "Acme",
                [NotificationParameters.ExpiresAt] = "2026-12-24T12:00:00Z",
            },
            usefulUntil);
}
