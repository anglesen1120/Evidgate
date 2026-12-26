using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.StorageUsageExpect;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Storage usage counts a generated script's page file exactly as a run-bound one: the daily row and ledger for one
/// run-bound and one script gigabyte held from 2026-02-27 match the hand-computed literals.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceScriptFileStorageUsageTests(PostgresTenancyFixture fixture)
{
    private const long OneGigabyte = 1_000_000_000;
    private const long TwoGigabytes = 2_000_000_000;
    private const decimal TwoGigabyteSeconds = 172_800_000_000_000m;

    [Fact]
    public async Task StorageUsage_RunBoundAndScriptArtifacts_MatchesHandComputedLiteral()
    {
        await using var world = await StorageUsageWorld.StartAsync(fixture);
        var seeded = await world.SeedOrgAsync("script-file", projects: 1);
        var (org, project, run) = (seeded.Org, seeded.Projects[0], seeded.RunId);
        await world.SeedArtifactAsync(org, project, run, "ready", OneGigabyte, Utc(2, 27), Utc(2, 27));
        var script = await ScriptFileSeed.SeedScriptAsync(fixture, world.Database, org, project);
        await ScriptFileSeed.SeedFileAsync(
            fixture,
            world.Database,
            store: null,
            org,
            project,
            script,
            new ScriptFileOptions { DeclaredBytes = OneGigabyte, CreatedAt = Utc(2, 27) });

        await world.DispatchAllAsync();

        (await world.DailyRowsAsync(org, project)).ShouldBe(new[]
        {
            ZeroDay(2, 24),
            ZeroDay(2, 25),
            ZeroDay(2, 26),
            Day(2, 27, TwoGigabytes, 2, TwoGigabyteSeconds, 0.071428571429m),
            Day(2, 28, TwoGigabytes, 2, TwoGigabyteSeconds, 0.071428571428m),
            Day(3, 1, TwoGigabytes, 2, TwoGigabyteSeconds, 0.064516129032m),
            Day(3, 2, TwoGigabytes, 2, TwoGigabyteSeconds, 0.064516129033m),
        });
        (await world.LedgerRowsAsync(org, project)).ShouldBe(new[]
        {
            Ledger(org, project, 2, 27, 0.071428571429m, "2026-02"),
            Ledger(org, project, 2, 28, 0.071428571428m, "2026-02"),
            Ledger(org, project, 3, 1, 0.064516129032m, "2026-03"),
            Ledger(org, project, 3, 2, 0.064516129033m, "2026-03"),
        });
    }
}
