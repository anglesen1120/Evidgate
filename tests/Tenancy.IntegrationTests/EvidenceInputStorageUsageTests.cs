using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.StorageUsageExpect;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Storage usage counts a run-less input artifact exactly as a run-bound one: the daily row and ledger for one
/// run-bound and one input gigabyte held from 2026-02-27 match the hand-computed literals.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceInputStorageUsageTests(PostgresTenancyFixture fixture)
{
    private const long OneGigabyte = 1_000_000_000;
    private const long TwoGigabytes = 2_000_000_000;
    private const decimal TwoGigabyteSeconds = 172_800_000_000_000m;

    [Fact]
    public async Task StorageUsage_RunBoundAndInputArtifacts_MatchesHandComputedLiteral()
    {
        await using var world = await StorageUsageWorld.StartAsync(fixture);
        var seeded = await world.SeedOrgAsync("input", projects: 1);
        var (org, project, run) = (seeded.Org, seeded.Projects[0], seeded.RunId);
        await world.SeedArtifactAsync(org, project, run, "ready", OneGigabyte, Utc(2, 27), Utc(2, 27));

        var inputId = Guid.CreateVersion7();
        await world.ExecuteAsync(
            """
            insert into public.artifact
                (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, media_type, bytes,
                 checksum, sensitivity, scan_state, state, created_at, updated_at)
            values
                (@id, @org_id, @project_id, null, null, null, 'requirement_document',
                 'org/' || @org_id::text || '/project/' || @project_id::text || '/input/' || @id::text,
                 'application/pdf', 1000000000, 'sha256:' || repeat('b', 64), 'normal', 'clean', 'ready',
                 timestamptz '2026-02-27T00:00:00Z', timestamptz '2026-02-27T00:00:00Z')
            """,
            ("id", inputId),
            ("org_id", org),
            ("project_id", project));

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
