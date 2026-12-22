// What the sweeper does when it cannot trust the store: a failed first listing, a store outage during the canary,
// and a wrong or emptied bucket each end the task having changed no row, no object and no audit. Every case seeds
// work the sweep would otherwise do (a stale upload, a marked lost row, an old orphan, a stuck pending_delete), so
// any partial change is visible.
using Amazon.S3.Model;
using Evidgate.Modules.Evidence.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class EvidenceSweeperSafetyTests(
    PostgresTenancyFixture fixture,
    SeaweedFsStore store,
    TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    private sealed record Work(Seeded Stale, Seeded Lost, Seeded OrphanObject, Seeded Pending);

    private static async Task<Work> SeedWorkAsync(EvidenceSweeperWorld world)
    {
        var mark = world.Clock.GetUtcNow() - TimeSpan.FromMinutes(50);
        var stale = await world.SeedAsync(
            ArtifactState.PendingUpload, createdAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(25));
        var lost = await world.SeedAsync(ArtifactState.Ready, storeObject: false);
        await world.SeedMarkedAsync(lost.ArtifactId, mark);
        var orphanObject = await world.SeedOrphanObjectAsync(world.Clock.GetUtcNow() - TimeSpan.FromHours(72));
        var pending = await world.SeedAsync(
            ArtifactState.PendingDelete,
            createdAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(3),
            updatedAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(3));
        return new Work(stale, lost, orphanObject, pending);
    }

    private static async Task<Work> AssertNothingChangedAsync(EvidenceSweeperWorld world, Work work)
    {
        (await world.RowAsync(work.Stale.ArtifactId)).ShouldBe((ArtifactState.PendingUpload, (string?)null));
        (await world.RowAsync(work.Lost.ArtifactId)).ShouldBe((ArtifactState.Ready, (string?)null));
        (await world.RowAsync(work.Pending.ArtifactId)).ShouldBe((ArtifactState.PendingDelete, (string?)null));
        (await world.ObjectExistsAsync(work.OrphanObject.ObjectKey)).ShouldBeTrue();
        (await world.ObjectExistsAsync(work.Pending.ObjectKey)).ShouldBeTrue();
        (await world.AuditsAsync()).ShouldBeEmpty();
        world.Spy.Count("delete").ShouldBe(0, "no object may be deleted when the store is not believed");
        world.Tasks.Enqueued.ShouldBeEmpty();
        return work;
    }

    [Fact]
    public async Task Sweep_FirstListingFails_ChangesNothing()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        var work = await SeedWorkAsync(world);
        world.Spy.ListOverride = (_, _, _) => throw EvidenceSweeperStorageSpy.Refusal("list");

        await Should.ThrowAsync<Evidgate.BuildingBlocks.ObjectStorage.ObjectStorageException>(world.RunAsync());

        await AssertNothingChangedAsync(world, work);
    }

    [Fact]
    public async Task Sweep_StoreOutage_FailsCanaryAndChangesNothing()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        var work = await SeedWorkAsync(world);
        await world.SeedAsync(ArtifactState.Ready);
        world.Spy.Fault = (op, _) => op == "head" ? EvidenceSweeperStorageSpy.Refusal("head") : null;

        await world.RunAsync();

        await AssertNothingChangedAsync(world, work);
    }

    [Fact]
    public async Task Sweep_WrongBucket_ChangesNothing()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(
            fixture, store, hosts, bucket: await EmptyBucketAsync());
        var work = await SeedWorkAsync(world);

        await world.RunAsync();

        await AssertNothingChangedAsync(world, work);
    }

    [Fact]
    public async Task Sweep_MissingBucket_ChangesNothing()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(
            fixture, store, hosts, bucket: "evidgate-absent-" + Guid.NewGuid().ToString("N"));
        var work = await SeedWorkAsync(world);

        await Should.ThrowAsync<Evidgate.BuildingBlocks.ObjectStorage.ObjectStorageException>(world.RunAsync());

        await AssertNothingChangedAsync(world, work);
    }

    private async Task<string> EmptyBucketAsync()
    {
        var bucket = "evidgate-empty-" + Guid.NewGuid().ToString("N");
        using var client = store.CreateClient();
        await client.PutBucketAsync(new PutBucketRequest { BucketName = bucket });
        return bucket;
    }
}
