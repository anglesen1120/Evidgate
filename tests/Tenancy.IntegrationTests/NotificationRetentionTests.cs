using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Notifications.Delivery;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// AC7, retention and grants: addresses are blanked 30 days after a terminal state, notifications are deleted
/// 90 days after creation, sealed invite tokens are swept after 24 hours, the schedule is hourly on the
/// maintenance queue, and only the worker scheduler role may execute the sweep.
/// </summary>
[Trait("Category", "Docker")]
public sealed class NotificationRetentionTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task Retention_BlanksAtThirtyDays_DeletesAtNinety_AndSweepsSealedInvitesAfterDay()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: false);
        var org = await world.SeedOrganizationAsync();
        var oldMembership = await world.SeedMembershipAsync(org, "old@example.test");
        var freshMembership = await world.SeedMembershipAsync(org, "fresh@example.test");
        var now = DateTimeOffset.UtcNow;

        var blanked = Guid.CreateVersion7();
        await world.SeedNotificationAsync(org, blanked, "failed", now.AddDays(-40), now.AddDays(-31), "blank@example.test");

        var keptAddress = Guid.CreateVersion7();
        await world.SeedNotificationAsync(org, keptAddress, "failed", now.AddDays(-40), now.AddDays(-20), "keep@example.test");

        var tooOld = Guid.CreateVersion7();
        await world.SeedNotificationAsync(org, tooOld, "pending", now.AddDays(-91), now.AddDays(-91), "old@example.test");

        var stillKept = Guid.CreateVersion7();
        await world.SeedNotificationAsync(org, stillKept, "pending", now.AddDays(-89), now.AddDays(-89), "kept@example.test");

        await world.SeedSealedInviteAsync(org, oldMembership, "sealed-token-old", now.AddHours(-25));
        await world.SeedSealedInviteAsync(org, freshMembership, "sealed-token-fresh", now.AddHours(-23));

        await world.RunRetentionAsync(1000);

        var blank = (await world.ReadAsync(blanked))!;
        blank.ShouldNotBeNull("a 40-day-old terminal row is kept but its address is blanked");
        blank.RecipientEmail.ShouldBeNull();
        blank.State.ShouldBe("failed");

        var keep = (await world.ReadAsync(keptAddress))!;
        keep.ShouldNotBeNull();
        keep.RecipientEmail.ShouldBe("keep@example.test", "blanking starts 30 days after the terminal state was recorded");

        (await world.ReadAsync(tooOld)).ShouldBeNull("rows older than 90 days are deleted");
        (await world.ReadAsync(stillKept)).ShouldNotBeNull("a row inside the 90-day window is kept");

        (await fixture.ScalarAsync<long>(
                database,
                $"select count(*) from public.invite_mail_secret where membership_id = '{oldMembership}'"))
            .ShouldBe(0, "a sealed token older than 24 hours is removed");
        (await fixture.ScalarAsync<long>(
                database,
                $"select count(*) from public.invite_mail_secret where membership_id = '{freshMembership}'"))
            .ShouldBe(1);
    }

    [Fact]
    public async Task Retention_BlanksSuppressedRowPastThirtyDays()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: false);
        var org = await world.SeedOrganizationAsync();
        var now = DateTimeOffset.UtcNow;
        var suppressed = Guid.CreateVersion7();
        await world.SeedNotificationAsync(org, suppressed, "suppressed", now.AddDays(-40), now.AddDays(-31), "suppressed@example.test");

        await world.RunRetentionAsync(1000);

        var row = (await world.ReadAsync(suppressed))!;
        row.State.ShouldBe("suppressed");
        row.RecipientEmail.ShouldBeNull("suppressed is terminal, so retention blanks its address after 30 days");
    }

    [Fact]
    public async Task Retention_RowOpenADayPastUsefulness_EndsInATerminalState()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: false);
        var org = await world.SeedOrganizationAsync();
        var now = DateTimeOffset.UtcNow;

        // Usefulness ends 24 h after creation, so these are two days, two days and one hour past it.
        var diedSending = Guid.CreateVersion7();
        await world.SeedNotificationAsync(org, diedSending, "sending", now.AddDays(-3), now.AddDays(-3));

        var lostItsTask = Guid.CreateVersion7();
        await world.SeedNotificationAsync(org, lostItsTask, "pending", now.AddDays(-3), now.AddDays(-3));

        var justExpired = Guid.CreateVersion7();
        await world.SeedNotificationAsync(org, justExpired, "pending", now.AddHours(-25), now.AddHours(-25));

        await world.RunRetentionAsync(1000);

        var dead = (await world.ReadAsync(diedSending))!;
        dead.State.ShouldBe("dead_letter");
        dead.LastErrorCode.ShouldBe("outcome_unknown");

        var failed = (await world.ReadAsync(lostItsTask))!;
        failed.State.ShouldBe("failed");
        failed.LastErrorCode.ShouldBe("expired_before_send");

        (await world.ReadAsync(justExpired))!.State.ShouldBe("pending", "its own task still gets a day to end it");
    }

    [Fact]
    public async Task RetentionFunction_IsExecutableOnlyByWorkerScheduler_AndAppCallIsRefused()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        await using var world = NotificationTestWorld.Start(fixture, database, emailEnabled: false);
        var org = await world.SeedOrganizationAsync();

        foreach (var (role, allowed) in new[]
                 {
                     ("evidgate_worker_sched", true),
                     ("evidgate_app", false),
                     ("evidgate_operator", false),
                     ("evidgate_worker", false),
                 })
        {
            (await fixture.ScalarAsync<bool>(
                    database,
                    $"select has_function_privilege('{role}', 'evidgate.notification_retention(integer)', 'EXECUTE')"))
                .ShouldBe(allowed, $"{role} execute grant");
        }

        await using var scope = await TenantScope.BeginAsync(world.AppConnectionString, org);
        var error = await scope.CaptureErrorAsync("select evidgate.notification_retention(10)");
        error.SqlState.ShouldBe("42501");
    }

    [Fact]
    public void RetentionSchedule_IsHourlyOnMaintenanceQueueWithBoundedPayload()
    {
        var schedule = NotificationRetentionSweeps.Schedule;

        schedule.Name.ShouldBe("notification.retention");
        schedule.Cron.ShouldBe("0 * * * *");
        schedule.Queue.ShouldBe(EvidgateSweeps.MaintenanceQueue);
        schedule.TaskType.ShouldBe(NotificationRetentionSweeps.TaskTypeName);
        schedule.PayloadFactory(DateTimeOffset.UnixEpoch).ShouldBe("{\"limit\":1000}");
    }
}
