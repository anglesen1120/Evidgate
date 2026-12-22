using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.StorageUsageExpect;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The storage usage daily roll-up over two organisations, three projects and a hand-computed fixture: the exact
/// bytes, held objects, byte-seconds, failures and ledger GB-month for a 28-day and a 31-day month, including
/// artifacts that appear and disappear at both midnights, plus the billing-key and midnight boundaries as
/// separately named tests.
/// </summary>
[Trait("Category", "Docker")]
public sealed class StorageUsageRollupFixtureTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task StorageUsageRollup_HandComputedFixture_MatchesLiteralsAcrossTwoMonths()
    {
        await using var world = await StorageUsageWorld.StartAsync(fixture);

        var orgA = await world.SeedOrgAsync("acme", projects: 2);
        var orgB = await world.SeedOrgAsync("globex", projects: 1);
        var (a1, a2) = (orgA.Projects[0], orgA.Projects[1]);
        var b1 = orgB.Projects[0];

        // Org A, project 1: appears/disappears inside days and exactly at both midnights, with
        // non-counting states, a rejected row failing on two days and a null-bytes artifact.
        await world.SeedArtifactAsync(orgA.Org, a1, orgA.RunId, "ready", 1_000_000_000, Utc(2, 26), Utc(2, 26));
        await world.SeedArtifactAsync(orgA.Org, a1, orgA.RunId, "ready", 1_000_000_000, Utc(2, 27), Utc(2, 27));
        await world.SeedArtifactAsync(orgA.Org, a1, orgA.RunId, "ready", 1_000_000_000, Utc(2, 27, 12), Utc(2, 27, 12));
        await world.SeedArtifactAsync(orgA.Org, a1, orgA.RunId, "pending_delete", 1_000_000_000, Utc(2, 27, 6), Utc(2, 28));
        await world.SeedArtifactAsync(orgA.Org, a1, orgA.RunId, "deleted", 1_000_000_000, Utc(2, 25, 12), Utc(2, 26));
        await world.SeedArtifactAsync(orgA.Org, a1, orgA.RunId, "uploaded", 700_000_000, Utc(2, 26), Utc(2, 26));
        await world.SeedArtifactAsync(orgA.Org, a1, orgA.RunId, "rejected", 300_000_000, Utc(2, 28, 3), Utc(2, 28, 18));
        await world.SeedArtifactAsync(orgA.Org, a1, orgA.RunId, "rejected", 400_000_000, Utc(3, 1, 10), Utc(3, 2, 12));
        await world.SeedArtifactAsync(orgA.Org, a1, orgA.RunId, "ready", null, Utc(2, 26, 18), Utc(2, 26, 18));
        await world.SeedArtifactAsync(orgA.Org, a1, orgA.RunId, "ready", 400_000_000, Utc(3, 2, 23), Utc(3, 2, 23));

        // Org A, project 2: a project whose only artifact is pending_upload.
        await world.SeedArtifactAsync(orgA.Org, a2, orgA.RunId, "pending_upload", 123, Utc(2, 26), Utc(2, 26));

        // Org B, project 1: held from midday on the 27th, so the 28th's GB-month increment is the first full day.
        await world.SeedArtifactAsync(orgB.Org, b1, orgB.RunId, "ready", 3_000_000_000, Utc(2, 27, 12), Utc(2, 27, 12));

        await world.DispatchAllAsync();

        (await world.DailyRowsAsync(orgA.Org, a1)).ShouldBe(new[]
        {
            Day(2, 24, 0, 0, 0m, 0m),
            Day(2, 25, 1_000_000_000, 1, 43_200_000_000_000m, 0.017857142857m),
            Day(2, 26, 1_000_000_000, 2, 86_400_000_000_000m, 0.035714285714m),
            Day(2, 27, 4_000_000_000, 5, 280_800_000_000_000m, 0.116071428572m),
            Day(2, 28, 3_000_000_000, 4, 259_200_000_000_000m, 0.107142857143m, failures: 1),
            Day(3, 1, 3_000_000_000, 4, 259_200_000_000_000m, 0.096774193548m),
            Day(3, 2, 3_400_000_000, 5, 260_640_000_000_000m, 0.097311827957m, failures: 1),
        });

        (await world.DailyRowsAsync(orgA.Org, a2)).ShouldBe(new[]
        {
            ZeroDay(2, 24), ZeroDay(2, 25), ZeroDay(2, 26), ZeroDay(2, 27),
            ZeroDay(2, 28), ZeroDay(3, 1), ZeroDay(3, 2),
        });

        (await world.DailyRowsAsync(orgB.Org, b1)).ShouldBe(new[]
        {
            Day(2, 24, 0, 0, 0m, 0m),
            Day(2, 25, 0, 0, 0m, 0m),
            Day(2, 26, 0, 0, 0m, 0m),
            Day(2, 27, 3_000_000_000, 1, 129_600_000_000_000m, 0.053571428571m),
            Day(2, 28, 3_000_000_000, 1, 259_200_000_000_000m, 0.107142857143m),
            Day(3, 1, 3_000_000_000, 1, 259_200_000_000_000m, 0.096774193548m),
            Day(3, 2, 3_000_000_000, 1, 259_200_000_000_000m, 0.096774193549m),
        });

        (await world.LedgerRowsAsync(orgA.Org, a1)).ShouldBe(new[]
        {
            Ledger(orgA.Org, a1, 2, 25, 0.017857142857m, "2026-02"),
            Ledger(orgA.Org, a1, 2, 26, 0.035714285714m, "2026-02"),
            Ledger(orgA.Org, a1, 2, 27, 0.116071428572m, "2026-02"),
            Ledger(orgA.Org, a1, 2, 28, 0.107142857143m, "2026-02"),
            Ledger(orgA.Org, a1, 3, 1, 0.096774193548m, "2026-03"),
            Ledger(orgA.Org, a1, 3, 2, 0.097311827957m, "2026-03"),
        });
        (await world.LedgerRowsAsync(orgA.Org, a2)).ShouldBeEmpty();
        (await world.LedgerRowsAsync(orgB.Org, b1)).ShouldBe(new[]
        {
            Ledger(orgB.Org, b1, 2, 27, 0.053571428571m, "2026-02"),
            Ledger(orgB.Org, b1, 2, 28, 0.107142857143m, "2026-02"),
            Ledger(orgB.Org, b1, 3, 1, 0.096774193548m, "2026-03"),
            Ledger(orgB.Org, b1, 3, 2, 0.096774193549m, "2026-03"),
        });
        (await world.RowCountAsync("select count(*) from public.usage_ledger_entry")).ShouldBe(10);
    }

    [Fact]
    public async Task StorageUsageRollup_BillingKeyContainsDay_TwoDaysGiveTwoLedgerRows()
    {
        await using var world = await StorageUsageWorld.StartAsync(fixture);
        var seeded = await world.SeedOrgAsync("key", projects: 1);
        var (org, project) = (seeded.Org, seeded.Projects[0]);
        await world.SeedArtifactAsync(org, project, seeded.RunId, "ready", 1_000_000_000, Utc(2, 27), Utc(2, 27));

        await world.InvokeProjectAsync(org, project);

        var rows = await world.LedgerRowsAsync(org, project);
        rows.ShouldBe(OneGigabyteLedger(org, project));
        rows[0].BillingKey.ShouldBe($"storage:{org:D}:{project:D}:2026-02-27:artifact_gb_month");
        rows[1].BillingKey.ShouldBe($"storage:{org:D}:{project:D}:2026-02-28:artifact_gb_month");
        rows.Select(row => row.BillingKey).Distinct().Count().ShouldBe(4);
    }

    [Fact]
    public async Task StorageUsageRollup_ArtifactsAtBothMidnights_ClippedToTheirOwnDays()
    {
        await using var world = await StorageUsageWorld.StartAsync(fixture);
        var seeded = await world.SeedOrgAsync("clip", projects: 1);
        var (org, project) = (seeded.Org, seeded.Projects[0]);

        // Created exactly at a midnight: belongs to the day that starts there, not the day that ends there.
        await world.SeedArtifactAsync(org, project, seeded.RunId, "ready", 1_000_000_000, Utc(2, 27), Utc(2, 27));
        // Deleted exactly at a midnight: held through the day before, gone from the day that starts there.
        await world.SeedArtifactAsync(org, project, seeded.RunId, "deleted", 1_000_000_000, Utc(2, 26, 12), Utc(2, 27));
        // Appears 30 minutes before a month end: 1,800 seconds of 200 MB in March.
        await world.SeedArtifactAsync(org, project, seeded.RunId, "ready", 200_000_000, Utc(3, 1, 23, 30), Utc(3, 1, 23, 30));

        await world.InvokeProjectAsync(org, project);

        (await world.DailyRowsAsync(org, project)).ShouldBe(new[]
        {
            Day(2, 24, 0, 0, 0m, 0m),
            Day(2, 25, 0, 0, 0m, 0m),
            Day(2, 26, 1_000_000_000, 1, 43_200_000_000_000m, 0.017857142857m),
            Day(2, 27, 1_000_000_000, 1, 86_400_000_000_000m, 0.035714285714m),
            Day(2, 28, 1_000_000_000, 1, 86_400_000_000_000m, 0.035714285715m),
            Day(3, 1, 1_200_000_000, 2, 86_760_000_000_000m, 0.032392473118m),
            Day(3, 2, 1_200_000_000, 2, 103_680_000_000_000m, 0.038709677420m),
        });
    }
}
