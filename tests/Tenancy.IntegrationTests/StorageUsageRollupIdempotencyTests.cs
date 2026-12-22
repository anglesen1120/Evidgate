using Evidgate.Modules.Evidence.Application.StorageUsage;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.StorageUsageExpect;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The failure and overlap behaviour of the daily roll-up: the same day twice, two workers at once, a ledger write
/// that throws after the daily insert, and the seven-day catch-up window (never today, never older than seven days).
/// </summary>
[Trait("Category", "Docker")]
public sealed class StorageUsageRollupIdempotencyTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task StorageUsageScan_SecondFireOfOneCycle_EnqueuesOneTaskPerProject()
    {
        await using var world = await StorageUsageWorld.StartAsync(fixture);
        var seeded = await world.SeedOrgAsync("fire", projects: 2);
        var org = seeded.Org;
        foreach (var project in seeded.Projects)
        {
            await world.SeedArtifactAsync(org, project, seeded.RunId, "ready", 1_000_000_000, Utc(2, 27), Utc(2, 27));
        }

        for (var fire = 0; fire < 2; fire++)
        {
            await world.InvokeAsync(StorageUsageSweeps.ScanTaskType, new { cycle = StorageUsageWorld.DefaultCycle }, orgId: null);
            await world.InvokeAsync(StorageUsageSweeps.OrgTaskType, new { cycle = StorageUsageWorld.DefaultCycle }, org);
        }

        (await world.TasksAsync(StorageUsageSweeps.OrgTaskType)).Count(task => task.Org == org).ShouldBe(1);
        (await world.TasksAsync(StorageUsageSweeps.ProjectTaskType)).Count(task => task.Org == org).ShouldBe(2);
    }

    [Fact]
    public async Task StorageUsageRollup_SameDayTwice_KeepsOneRowAndOneLedgerRow()
    {
        await using var world = await StorageUsageWorld.StartAsync(fixture);
        var seeded = await world.SeedOrgAsync("twice");
        var (org, project) = (seeded.Org, seeded.Projects[0]);
        await OneGigabyteAsync(world, seeded);

        await world.InvokeProjectAsync(org, project);
        world.Fault.Calls.ShouldBe(4);
        (await world.DailyRowsAsync(org, project)).ShouldBe(OneGigabyteDailyWindow());
        (await world.LedgerRowsAsync(org, project)).ShouldBe(OneGigabyteLedger(org, project));

        await world.InvokeProjectAsync(org, project);
        world.Fault.Calls.ShouldBe(4);
        (await world.DailyRowsAsync(org, project)).ShouldBe(OneGigabyteDailyWindow());
        (await world.LedgerRowsAsync(org, project)).ShouldBe(OneGigabyteLedger(org, project));
        (await world.RowCountAsync("select count(*) from public.storage_usage_daily")).ShouldBe(7);
    }

    [Fact]
    public async Task StorageUsageRollup_TwoWorkersConcurrently_ConvergeToOneRowAndOneLedgerRow()
    {
        await using var world = await StorageUsageWorld.StartAsync(fixture);
        var seeded = await world.SeedOrgAsync("race");
        var (org, project) = (seeded.Org, seeded.Projects[0]);
        await OneGigabyteAsync(world, seeded);

        await Task.WhenAll(
            Task.Run(() => world.InvokeProjectAsync(org, project), TestContext.Current.CancellationToken),
            Task.Run(() => world.InvokeProjectAsync(org, project), TestContext.Current.CancellationToken));

        (await world.DailyRowsAsync(org, project)).ShouldBe(OneGigabyteDailyWindow());
        (await world.LedgerRowsAsync(org, project)).ShouldBe(OneGigabyteLedger(org, project));
        (await world.RowCountAsync("select count(*) from public.storage_usage_daily")).ShouldBe(7);
        (await world.RowCountAsync("select count(*) from public.usage_ledger_entry")).ShouldBe(4);
        world.Fault.Calls.ShouldBe(4);
    }

    [Fact]
    public async Task StorageUsageRollup_LedgerFailure_RollsBackDailyRowAndNextRunProducesBoth()
    {
        await using var world = await StorageUsageWorld.StartAsync(fixture);
        var seeded = await world.SeedOrgAsync("crash");
        var (org, project) = (seeded.Org, seeded.Projects[0]);
        await OneGigabyteAsync(world, seeded);

        world.Fault.FailNext = new InvalidOperationException("injected ledger failure");
        await Should.ThrowAsync<InvalidOperationException>(() => world.InvokeProjectAsync(org, project));

        world.Fault.Calls.ShouldBe(1);
        // The three zero days before the failing positive day committed; the failing day's insert rolled back with
        // its missing ledger row, and the later days were never reached.
        (await world.DailyRowsAsync(org, project)).ShouldBe(new[]
        {
            ZeroDay(2, 24),
            ZeroDay(2, 25),
            ZeroDay(2, 26),
        });
        (await world.LedgerRowsAsync(org, project)).ShouldBeEmpty();

        await world.InvokeProjectAsync(org, project);
        world.Fault.Calls.ShouldBe(5);
        (await world.DailyRowsAsync(org, project)).ShouldBe(OneGigabyteDailyWindow());
        (await world.LedgerRowsAsync(org, project)).ShouldBe(OneGigabyteLedger(org, project));
        (await world.RowCountAsync("select count(*) from public.storage_usage_daily")).ShouldBe(7);
    }

    [Fact]
    public async Task StorageUsageRollup_MissedDaysCatchUp_NeverTodayOrOlderThanSevenDays()
    {
        await using var world = await StorageUsageWorld.StartAsync(fixture);
        var seeded = await world.SeedOrgAsync("catchup");
        var (org, project) = (seeded.Org, seeded.Projects[0]);

        // Held since before the window, one held today (outside it), and one that left a week before the window.
        await world.SeedArtifactAsync(
            org, project, seeded.RunId, "ready", 1_000_000_000, Utc(2, 1), Utc(2, 1));
        await world.SeedArtifactAsync(
            org, project, seeded.RunId, "ready", 999, Utc(3, 3), Utc(3, 3));
        await world.SeedArtifactAsync(
            org, project, seeded.RunId, "deleted", 500_000_000, Utc(1, 1), Utc(2, 23));

        await world.InvokeProjectAsync(org, project);

        var rows = await world.DailyRowsAsync(org, project);
        rows.ShouldBe(new[]
        {
            Day(2, 24, 1_000_000_000, 1, 86_400_000_000_000m, 0.035714285714m),
            Day(2, 25, 1_000_000_000, 1, 86_400_000_000_000m, 0.035714285715m),
            Day(2, 26, 1_000_000_000, 1, 86_400_000_000_000m, 0.035714285714m),
            Day(2, 27, 1_000_000_000, 1, 86_400_000_000_000m, 0.035714285714m),
            Day(2, 28, 1_000_000_000, 1, 86_400_000_000_000m, 0.035714285714m),
            Day(3, 1, 1_000_000_000, 1, 86_400_000_000_000m, 0.032258064516m),
            Day(3, 2, 1_000_000_000, 1, 86_400_000_000_000m, 0.032258064516m),
        });

        var ledger = await world.LedgerRowsAsync(org, project);
        ledger.Select(row => row.BillingKey).ShouldBe(new[]
        {
            $"storage:{org:D}:{project:D}:2026-02-24:artifact_gb_month",
            $"storage:{org:D}:{project:D}:2026-02-25:artifact_gb_month",
            $"storage:{org:D}:{project:D}:2026-02-26:artifact_gb_month",
            $"storage:{org:D}:{project:D}:2026-02-27:artifact_gb_month",
            $"storage:{org:D}:{project:D}:2026-02-28:artifact_gb_month",
            $"storage:{org:D}:{project:D}:2026-03-01:artifact_gb_month",
            $"storage:{org:D}:{project:D}:2026-03-02:artifact_gb_month",
        });
        (await world.RowCountAsync(
            $"select count(*) from public.storage_usage_daily where day < date '2026-02-24' or day >= date '2026-03-03'"))
            .ShouldBe(0);

        // A second run on the same day catches up nothing and bills nothing twice.
        await world.InvokeProjectAsync(org, project);
        world.Fault.Calls.ShouldBe(7);
        (await world.DailyRowsAsync(org, project)).ShouldBe(rows);
        (await world.LedgerRowsAsync(org, project)).ShouldBe(ledger);
    }

    private static Task<Guid> OneGigabyteAsync(
        StorageUsageWorld world,
        (Guid Org, IReadOnlyList<Guid> Projects, Guid RunId) seeded) =>
        world.SeedArtifactAsync(
            seeded.Org,
            seeded.Projects[0],
            seeded.RunId,
            "ready",
            1_000_000_000,
            Utc(2, 27),
            Utc(2, 27));
}
