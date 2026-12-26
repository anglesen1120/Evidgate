using Evidgate.Modules.Evidence.Application.Deletion;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Retention and the metadata purge treat a generated script's page file like any other file: it has no run, so it
/// is due by age alone, and once deleted its row leaves with the metadata window.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceRetentionScriptFileTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<SeaweedFsStore>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Retention_ExpiredScriptFile_DeletesItLikeARunFileAndKeepsAFreshOne()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(fixture, store);
        var tenant = await world.SeedTenantAsync();
        var script = await ScriptFileSeed.SeedScriptAsync(fixture, world.Database, tenant.Org, tenant.Project);
        var expired = await SeedFileAsync(world, tenant, script, new ScriptFileOptions { CreatedAt = Now.AddDays(-15) });
        var expiresAtPast = await SeedFileAsync(
            world,
            tenant,
            script,
            new ScriptFileOptions { CreatedAt = Now, ExpiresAt = Now.AddSeconds(-1) });
        var fresh = await SeedFileAsync(world, tenant, script, new ScriptFileOptions { CreatedAt = Now.AddDays(-2) });
        var runBoundControl = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);

        await world.RunRetentionAsync(tenant, Now);

        foreach (var (id, key) in new[]
                 {
                     (expired.ArtifactId, expired.ObjectKey),
                     (expiresAtPast.ArtifactId, expiresAtPast.ObjectKey),
                     (runBoundControl.Id, runBoundControl.ObjectKey),
                 })
        {
            (await world.StateAsync(tenant, id)).ShouldBe("deleted");
            (await world.ObjectExistsAsync(key)).ShouldBeFalse();
            (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, id)).ShouldBe(1);
        }

        (await world.StateAsync(tenant, fresh.ArtifactId)).ShouldBe("ready");
        (await world.ObjectExistsAsync(fresh.ObjectKey)).ShouldBeTrue();
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction)).ShouldBe(3);
    }

    [Fact]
    public async Task MetadataPurge_DeletedScriptFilePastTheWindow_RemovesTheRow()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(fixture, store);
        var tenant = await world.SeedTenantAsync();
        var script = await ScriptFileSeed.SeedScriptAsync(fixture, world.Database, tenant.Org, tenant.Project);
        var cutoff = Now.AddDays(-90);
        var older = await SeedFileAsync(
            world,
            tenant,
            script,
            new ScriptFileOptions { State = "deleted", CreatedAt = cutoff.AddSeconds(-1), StoreObject = false });
        var younger = await SeedFileAsync(
            world,
            tenant,
            script,
            new ScriptFileOptions { State = "deleted", CreatedAt = cutoff.AddSeconds(1), StoreObject = false });

        var result = await world.PurgeMetadataAsync(tenant.Org, 90, Now, 500, dryRun: false);

        result.Removed.ShouldBe(1);
        result.Referenced.ShouldBe(0, "no reference table names a script file");
        (await world.RowExistsAsync(tenant, older.ArtifactId)).ShouldBeFalse();
        (await world.RowExistsAsync(tenant, younger.ArtifactId)).ShouldBeTrue("one second short of the window stays");
    }

    private Task<Seeded> SeedFileAsync(
        EvidenceRetentionWorld world, RetentionTenant tenant, Guid script, ScriptFileOptions options) =>
        ScriptFileSeed.SeedFileAsync(
            fixture, world.Database, store, tenant.Org, tenant.Project, script, options);
}
