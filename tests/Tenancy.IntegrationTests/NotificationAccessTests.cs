using System.Globalization;
using Evidgate.Modules.Notifications.Contracts;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// AC7, access half: a tenant reads only its own rows, the app role can neither update a terminal row nor delete a
/// notification, the state machine refuses skipped transitions, the database refuses secret/link/nested params and
/// an organisation delete cascades both new tables.
/// </summary>
[Trait("Category", "Docker")]
public sealed class NotificationAccessTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task OtherOrg_CannotReadNotificationOrSealedInvite()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var orgA = await world.SeedOrganizationAsync("Org A");
        var orgB = await world.SeedOrganizationAsync("Org B");
        var membership = await world.SeedMembershipAsync(orgA);
        var id = await world.EnqueueAndGetIdAsync(orgA, SupportRequest("support:rls"));
        await world.SeedSealedInviteAsync(orgA, membership, "sealed-blob", world.Clock.GetUtcNow());

        await using (var other = await TenantScope.BeginAsync(fixture.AppConnectionString(database), orgB))
        {
            (await other.ScalarAsync<long>(
                    "select count(*)::bigint from public.notification where id = @id",
                    ("id", id)))
                .ShouldBe(0, "the other tenant cannot see the notification");
            (await other.ScalarAsync<long>(
                    "select count(*)::bigint from public.invite_mail_secret where membership_id = @membership",
                    ("membership", membership)))
                .ShouldBe(0, "the other tenant cannot see the sealed token");
        }

        await using (var own = await TenantScope.BeginAsync(fixture.AppConnectionString(database), orgA))
        {
            (await own.ScalarAsync<long>(
                    "select count(*)::bigint from public.notification where id = @id",
                    ("id", id)))
                .ShouldBe(1);
            (await own.ScalarAsync<long>(
                    "select count(*)::bigint from public.invite_mail_secret where membership_id = @membership",
                    ("membership", membership)))
                .ShouldBe(1);
        }
    }

    [Fact]
    public async Task AppRole_CannotUpdateTerminalRowOrDeleteNotification()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var org = await world.SeedOrganizationAsync();
        var id = Guid.CreateVersion7();
        await world.SeedNotificationAsync(org, id, "failed", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(-1));

        await using (var scope = await TenantScope.BeginAsync(fixture.AppConnectionString(database), org))
        {
            var error = await scope.CaptureErrorAsync(
                "update public.notification set last_error_code = 'tampered' where id = @id",
                ("id", id));
            error.SqlState.ShouldBe("23514", "the terminal guard refuses an edit to a failed row");
            error.MessageText.ShouldContain("notification_terminal");
        }

        await using (var scope = await TenantScope.BeginAsync(fixture.AppConnectionString(database), org))
        {
            var error = await scope.CaptureErrorAsync(
                "delete from public.notification where id = @id",
                ("id", id));
            error.SqlState.ShouldBe("42501", "evidgate_app holds no DELETE privilege on notification");
        }

        var row = (await world.ReadAsync(id))!;
        row.State.ShouldBe("failed");
        row.LastErrorCode.ShouldBeNull();
    }

    [Fact]
    public async Task StateMachine_RefusesSkippedTransitionsAndInvalidStates()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var org = await world.SeedOrganizationAsync();
        var id = await world.EnqueueAndGetIdAsync(org, SupportRequest("support:transitions"));

        var toSent = await RejectedAsync(
            database,
            org,
            "update public.notification set state = 'sent', sent_at = now() where id = @id",
            ("id", id));
        toSent.SqlState.ShouldBe("23514");
        toSent.MessageText.ShouldContain("notification_transition");

        var toDeadLetter = await RejectedAsync(
            database,
            org,
            "update public.notification set state = 'dead_letter' where id = @id",
            ("id", id));
        toDeadLetter.SqlState.ShouldBe("23514");
        toDeadLetter.MessageText.ShouldContain("notification_transition");

        var invalidState = await RejectedAsync(
            database,
            org,
            "update public.notification set state = 'bogus' where id = @id",
            ("id", id));
        invalidState.SqlState.ShouldBe("23514");

        var pending = (await world.ReadAsync(id))!;
        pending.State.ShouldBe("pending");
    }

    [Fact]
    public async Task ParamsCheck_RefusesUnknownKeyTokenValueAndNestedValue_AndAcceptsAllowlisted()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var org = await world.SeedOrganizationAsync();

        var cases = new (string Label, string Params)[]
        {
            ("link key", """{"organization_name":"Acme","link":"https://app.evidgate.test/invite"}"""),
            ("token value", """{"organization_name":"evgi_AbCdEf123456_"}"""),
            ("nested value", """{"organization_name":{"nested":"Acme"}}"""),
            ("oversized value", "{\"organization_name\":\"" + new string('z', 201) + "\"}"),
        };

        foreach (var (label, parameters) in cases)
        {
            var error = await RejectedAsync(
                database,
                org,
                InsertSql(),
                ("id", Guid.CreateVersion7()),
                ("org", org),
                ("key", "support:" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)),
                ("params", parameters));
            error.SqlState.ShouldBe("23514", label);
            error.ConstraintName.ShouldBe("notification_params_check", label);
        }

        await using (var scope = await TenantScope.BeginAsync(fixture.AppConnectionString(database), org))
        {
            await scope.ExecuteAsync(
                InsertSql(),
                ("id", Guid.CreateVersion7()),
                ("org", org),
                ("key", "support:params-ok"),
                ("params", """{"organization_name":"Acme","expires_at":"2026-12-24T12:00:00Z"}"""));
            await scope.CommitAsync();
        }

        (await fixture.ScalarAsync<long>(
                database,
                $"select count(*) from public.notification where org_id = '{org}'"))
            .ShouldBe(1);
    }

    [Fact]
    public async Task OrganizationDelete_CascadesNotificationAndSealedInvite()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database);
        var org = await world.SeedOrganizationAsync();
        var membership = await world.SeedMembershipAsync(org);
        var notificationId = await world.EnqueueAndGetIdAsync(org, SupportRequest("support:cascade"));
        await world.SeedSealedInviteAsync(org, membership, "sealed-blob", world.Clock.GetUtcNow());

        // Membership rows do not cascade from the organization, so an erasure removes them first;
        // the sealed invite leaves with its membership and the notification with its organization.
        await fixture.ExecuteAsync(database, $"delete from public.membership where org_id = '{org}'");
        (await fixture.ScalarAsync<long>(database, $"select count(*) from public.invite_mail_secret where org_id = '{org}'"))
            .ShouldBe(0);

        await fixture.ExecuteAsync(database, $"delete from public.organization where id = '{org}'");

        (await fixture.ScalarAsync<long>(database, $"select count(*) from public.notification where org_id = '{org}'"))
            .ShouldBe(0);
        (await world.ReadAsync(notificationId)).ShouldBeNull();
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

    private static string InsertSql() =>
        """
        insert into public.notification
          (id, org_id, notification_key, template, locale, recipient_email, params, expires_at)
        values
          (@id, @org, @key, 'support_grant', 'en', 'probe@example.test', cast(@params as jsonb), now() + interval '1 day')
        """;

    private static NotificationRequest SupportRequest(string key) =>
        new(
            key,
            NotificationTemplates.SupportGrant,
            "ops@example.test",
            "en",
            new Dictionary<string, string>
            {
                [NotificationParameters.OrganizationName] = "Acme",
                [NotificationParameters.ExpiresAt] = "2026-12-24T12:00:00Z",
            });
}
