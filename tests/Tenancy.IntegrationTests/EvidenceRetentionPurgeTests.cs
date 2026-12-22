using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The metadata purge boundary. A row exactly at the window goes with its masking-event children; a row one
/// second inside the window stays; a row named by a raw report or frozen with an <c>attempt_id</c> stays and is
/// counted as referenced. A dry run reports the same counts without removing anything.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceRetentionPurgeTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<SeaweedFsStore>
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly SeaweedFsStore _store = store;

    [Fact]
    public async Task MetadataPurge_BoundaryRemovesAtTheInstantAndKeepsTheYoungerRow_WithChildren()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var asOf = WholeSecondNow();
        var cutoff = asOf.AddDays(-90);
        var younger = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed { State = "deleted", CreatedAt = cutoff.AddSeconds(1), StoreObject = false },
            asOf);
        var atInstant = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed { State = "deleted", CreatedAt = cutoff, StoreObject = false },
            asOf);
        var older = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed { State = "rejected", CreatedAt = cutoff.AddSeconds(-1), StoreObject = false },
            asOf);
        await world.SeedMaskingEventAsync(tenant, atInstant.Id);
        await world.SeedMaskingEventAsync(tenant, older.Id);

        var result = await world.PurgeMetadataAsync(tenant.Org, 90, asOf, 500, dryRun: false);

        result.Removed.ShouldBe(2);
        result.Referenced.ShouldBe(0);
        (await world.RowExistsAsync(tenant, younger.Id)).ShouldBeTrue("one second short of the window stays");
        (await world.RowExistsAsync(tenant, atInstant.Id)).ShouldBeFalse();
        (await world.RowExistsAsync(tenant, older.Id)).ShouldBeFalse();
        (await world.MaskingEventCountAsync(atInstant.Id)).ShouldBe(0);
        (await world.MaskingEventCountAsync(older.Id)).ShouldBe(0);
    }

    [Fact]
    public async Task MetadataPurge_ReferencedAndFrozenRowsStayAndAreCounted()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var asOf = WholeSecondNow();
        var old = asOf.AddDays(-90).AddDays(-5);
        var referenced = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed { State = "deleted", CreatedAt = old, StoreObject = false },
            asOf);
        var frozen = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed
            {
                State = "rejected",
                CreatedAt = old,
                StoreObject = false,
                AttemptId = Guid.CreateVersion7(),
                SkipForeignKeys = true,
            },
            asOf);
        var purgeable = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed { State = "deleted", CreatedAt = old, StoreObject = false },
            asOf);
        await world.SeedRawReportAsync(tenant, referenced.Id);

        var result = await world.PurgeMetadataAsync(tenant.Org, 90, asOf, 500, dryRun: false);

        result.Removed.ShouldBe(1, "only the unreferenced, unfrozen row is removable");
        result.Referenced.ShouldBe(2, "the raw_report row and the attempt_id row are kept and counted");
        (await world.RowExistsAsync(tenant, referenced.Id)).ShouldBeTrue();
        (await world.RowExistsAsync(tenant, frozen.Id)).ShouldBeTrue();
        (await world.RowExistsAsync(tenant, purgeable.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task MetadataPurge_DryRun_ReportsTheCountsAndRemovesNothing()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var asOf = WholeSecondNow();
        var purgeable = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed
            {
                State = "deleted",
                CreatedAt = asOf.AddDays(-120),
                StoreObject = false,
            },
            asOf);
        await world.SeedMaskingEventAsync(tenant, purgeable.Id);

        var result = await world.PurgeMetadataAsync(tenant.Org, 90, asOf, 500, dryRun: true);

        result.Removed.ShouldBe(1);
        (await world.RowExistsAsync(tenant, purgeable.Id)).ShouldBeTrue();
        (await world.MaskingEventCountAsync(purgeable.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task ProjectMetadataPolicy_ShortensTheWindow()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        await world.SetPolicyAsync(tenant, artifactDays: 5, metadataDays: 30);
        var asOf = WholeSecondNow();
        var underPolicy = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed { State = "deleted", CreatedAt = asOf.AddDays(-40), StoreObject = false },
            asOf);
        var inside = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed { State = "deleted", CreatedAt = asOf.AddDays(-20), StoreObject = false },
            asOf);

        var result = await world.PurgeMetadataAsync(tenant.Org, 90, asOf, 500, dryRun: false);

        result.Removed.ShouldBe(1);
        (await world.RowExistsAsync(tenant, underPolicy.Id)).ShouldBeFalse();
        (await world.RowExistsAsync(tenant, inside.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task MetadataPurge_RowsNamedByReprocessOrIntake_StayAndAreCounted()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var asOf = WholeSecondNow();
        var old = asOf.AddDays(-100);
        var reportRow = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { State = "deleted", CreatedAt = old, StoreObject = false }, asOf);
        var reprocessRow = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { State = "deleted", CreatedAt = old, StoreObject = false }, asOf);
        var intakeRow = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { State = "rejected", CreatedAt = old, StoreObject = false }, asOf);
        var purgeable = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { State = "deleted", CreatedAt = old, StoreObject = false }, asOf);
        var source = await world.SeedRawReportAsync(tenant, reportRow.Id);
        await world.SeedReprocessAsync(tenant, reprocessRow.Id, source);
        await world.SeedIntakeAsync(tenant, intakeRow.Id);

        var result = await world.PurgeMetadataAsync(tenant.Org, 90, asOf, 500, dryRun: false);

        result.Removed.ShouldBe(1, "only the row no other record names is removable");
        result.Referenced.ShouldBe(3, "raw_report, reprocess and intake references each keep their artifact");
        (await world.RowExistsAsync(tenant, reportRow.Id)).ShouldBeTrue();
        (await world.RowExistsAsync(tenant, reprocessRow.Id)).ShouldBeTrue();
        (await world.RowExistsAsync(tenant, intakeRow.Id)).ShouldBeTrue();
        (await world.RowExistsAsync(tenant, purgeable.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task MetadataPurge_BatchLimit_CapsAtFiveHundredAndALaterCallTakesTheRest()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        // The definer caps as-of at the database's clock, so the rows are old rather than the caller being early.
        await world.SeedBulkAsync(tenant, rejected: 501, ready: 0, pendingDelete: 0, ageDays: 100);
        var asOf = WholeSecondNow();

        var first = await world.PurgeMetadataAsync(tenant.Org, 90, asOf, 10_000, dryRun: false);

        first.Removed.ShouldBe(500, "one purge call removes at most the 500-row batch");
        first.Referenced.ShouldBe(0);
        (await CountArtifactsAsync(world.Database, tenant)).ShouldBe(
            1, "the row past the batch stays for the next call");

        var second = await world.PurgeMetadataAsync(tenant.Org, 90, asOf, 10_000, dryRun: false);

        second.Removed.ShouldBe(1);
        (await CountArtifactsAsync(world.Database, tenant)).ShouldBe(0);
    }

    private Task<long> CountArtifactsAsync(string database, RetentionTenant tenant) =>
        _fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.artifact where org_id = '{tenant.Org:D}'");

    private static DateTimeOffset WholeSecondNow()
    {
        var now = DateTimeOffset.UtcNow;
        return new DateTimeOffset(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
    }
}
