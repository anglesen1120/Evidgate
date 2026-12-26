using Evidgate.Modules.Evidence.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The orphan sweeper over a generated script's page files: an object a live row accounts for is kept, a script key
/// no row names is reaped, a stale upload is rejected, and a ready row whose object is gone is rejected.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceSweeperScriptFileTests(
    PostgresTenancyFixture fixture,
    SeaweedFsStore store,
    TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    [Fact]
    public async Task Sweep_ScriptKey_KeepsAccountedObject_AndDeletesUnreferencedScriptKey()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        var script = await SeedScriptAsync(world);
        var accounted = await SeedFileAsync(world, script);
        var old = world.Clock.GetUtcNow() - TimeSpan.FromHours(100);
        world.Age(accounted.ObjectKey, old);

        var unreferencedId = Guid.CreateVersion7();
        var unreferencedKey = ArtifactKeyMinter.Script(world.Org, world.Project, script, unreferencedId);
        await world.PutAsync(unreferencedKey, "orphan-script-file"u8.ToArray());
        world.Age(unreferencedKey, old);

        await world.RunAsync();

        (await world.ObjectExistsAsync(accounted.ObjectKey)).ShouldBeTrue(
            "a ready script row still accounts for its object");
        (await world.ObjectExistsAsync(unreferencedKey)).ShouldBeFalse(
            "a script key no row names is an orphan once past the grace period");
        (await world.AuditsAsync()).ShouldBe(
            [$"artifact.swept_orphan|artifact|{unreferencedId:D}|system/system|"]);
    }

    [Fact]
    public async Task Sweep_StaleScriptUpload_RejectsAsUploadExpiredAndKeepsAYoungerOne()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        var script = await SeedScriptAsync(world);
        var stale = await SeedFileAsync(world, script, Pending(world.Clock.GetUtcNow() - TimeSpan.FromHours(25)));
        var younger = await SeedFileAsync(world, script, Pending(world.Clock.GetUtcNow() - TimeSpan.FromHours(23)));
        await world.PutAsync(world.StagingKey(stale.ArtifactId), "partial"u8.ToArray());
        await world.PutAsync(world.StagingKey(younger.ArtifactId), "partial"u8.ToArray());

        await world.RunAsync();

        (await world.RowAsync(stale.ArtifactId)).ShouldBe((ArtifactState.Rejected, ArtifactFailureCode.UploadExpired));
        (await world.RowAsync(younger.ArtifactId)).ShouldBe((ArtifactState.PendingUpload, (string?)null));
        (await world.ObjectExistsAsync(world.StagingKey(stale.ArtifactId))).ShouldBeFalse();
        (await world.ObjectExistsAsync(world.StagingKey(younger.ArtifactId))).ShouldBeTrue();
        (await world.AuditsAsync()).ShouldBe(
            [$"artifact.sweep_rejected|artifact|{stale.ArtifactId:D}|system/system|upload_expired"]);
    }

    [Fact]
    public async Task Sweep_ScriptFileWithoutObject_IsRejectedOnlyAfterTheSecondSighting()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        var script = await SeedScriptAsync(world);
        // The newest row is present, so the bucket answers for the tenant and an absence is believed.
        var witness = await SeedFileAsync(
            world, script, new ScriptFileOptions { CreatedAt = world.Clock.GetUtcNow() + TimeSpan.FromHours(1) });
        var lost = await SeedFileAsync(
            world, script, new ScriptFileOptions { CreatedAt = world.Clock.GetUtcNow(), StoreObject = false });

        await world.RunAsync();

        (await world.RowAsync(lost.ArtifactId)).ShouldBe((ArtifactState.Ready, (string?)null));
        world.Advance(TimeSpan.FromMinutes(46));
        await world.RunAsync();

        (await world.RowAsync(lost.ArtifactId)).ShouldBe((ArtifactState.Rejected, ArtifactFailureCode.ObjectMissing));
        (await world.RowAsync(witness.ArtifactId)).ShouldBe((ArtifactState.Ready, (string?)null));
        (await world.AuditsAsync()).ShouldBe(
            [$"artifact.sweep_rejected|artifact|{lost.ArtifactId:D}|system/system|object_missing"]);
    }

    private static ScriptFileOptions Pending(DateTimeOffset createdAt) =>
        new()
        {
            State = ArtifactState.PendingUpload,
            ScanState = ArtifactScanState.Pending,
            CreatedAt = createdAt,
            StoreObject = false,
        };

    private Task<Guid> SeedScriptAsync(EvidenceSweeperWorld world) =>
        ScriptFileSeed.SeedScriptAsync(fixture, world.Database, world.Org, world.Project);

    private Task<Seeded> SeedFileAsync(EvidenceSweeperWorld world, Guid script, ScriptFileOptions? options = null) =>
        ScriptFileSeed.SeedFileAsync(
            fixture,
            world.Database,
            store,
            world.Org,
            world.Project,
            script,
            options ?? new ScriptFileOptions { CreatedAt = world.Clock.GetUtcNow() });
}
