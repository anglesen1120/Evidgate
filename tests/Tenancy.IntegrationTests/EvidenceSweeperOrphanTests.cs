// The orphan half of the sweeper: an old object no live row accounts for is deleted and audited; one still inside
// the 48 h grace is kept; objects whose key is unknown or belongs to another organisation are never touched; objects
// live rows still account for (ready, pending_delete, pending upload staging) are kept.
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.Modules.Evidence.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class EvidenceSweeperOrphanTests(
    PostgresTenancyFixture fixture,
    SeaweedFsStore store,
    TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    [Fact]
    public async Task Sweep_OrphanObject_KeptAtFortySevenHours_DeletedAtFortyNine()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() + TimeSpan.FromHours(1));
        var orphan = await world.SeedOrphanObjectAsync(world.Clock.GetUtcNow() - TimeSpan.FromHours(47));

        await world.RunAsync();

        (await world.ObjectExistsAsync(orphan.ObjectKey)).ShouldBeTrue("47 h is inside the 48 h grace");
        world.Spy.KeysOf("delete").ShouldNotContain(orphan.ObjectKey);
        (await world.AuditsAsync()).ShouldBeEmpty();

        world.Age(orphan.ObjectKey, world.Clock.GetUtcNow() - TimeSpan.FromHours(49));
        await world.RunAsync();

        (await world.ObjectExistsAsync(orphan.ObjectKey)).ShouldBeFalse("past the 48 h grace with no row, the object is an orphan");
        (await world.AuditsAsync()).ShouldBe(
            [$"artifact.swept_orphan|artifact|{orphan.ArtifactId:D}|system/system|"]);
    }

    [Fact]
    public async Task Sweep_LeftoverOfRejectedRow_IsDeleted()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() + TimeSpan.FromHours(1));
        var leftover = await world.SeedAsync(ArtifactState.Rejected, failureCode: ArtifactFailureCode.SecretRejected);
        world.Age(leftover.ObjectKey, world.Clock.GetUtcNow() - TimeSpan.FromHours(49));

        await world.RunAsync();

        (await world.ObjectExistsAsync(leftover.ObjectKey)).ShouldBeFalse(
            "a rejected row does not account for its object");
        (await world.AuditsAsync()).ShouldBe(
            [$"artifact.swept_orphan|artifact|{leftover.ArtifactId:D}|system/system|"]);
    }

    [Fact]
    public async Task Sweep_AccountedObjects_AreKeptRegardlessOfAge()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        var ready = await world.SeedAsync(ArtifactState.Ready);
        var pending = await world.SeedAsync(ArtifactState.PendingDelete);
        var uploading = await world.SeedAsync(ArtifactState.PendingUpload, storeObject: false);
        var stagingKey = world.StagingKey(uploading.ArtifactId);
        await world.PutAsync(stagingKey, "partial"u8.ToArray());
        var old = world.Clock.GetUtcNow() - TimeSpan.FromHours(100);
        world.Age(ready.ObjectKey, old);
        world.Age(pending.ObjectKey, old);
        world.Age(stagingKey, old);

        await world.RunAsync();

        (await world.ObjectExistsAsync(ready.ObjectKey)).ShouldBeTrue("a ready row still accounts for its object");
        (await world.ObjectExistsAsync(pending.ObjectKey)).ShouldBeTrue("a pending_delete row accounts for its object");
        (await world.ObjectExistsAsync(stagingKey)).ShouldBeTrue("the staging object of a live upload is not an orphan");
        (await world.AuditsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Sweep_UnknownKeys_AreLeftAlone()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() + TimeSpan.FromHours(1));
        var old = world.Clock.GetUtcNow() - TimeSpan.FromHours(100);
        var keys = new[]
        {
            $"org/{world.Org:D}/notes.txt",
            $"org/{world.Org:D}/project/not-a-uuid/run/{world.RunId:D}/attempt/x/1/{Guid.CreateVersion7():D}",
            $"pending/{world.Org:D}/not-a-uuid",
        };
        foreach (var key in keys)
        {
            await world.PutAsync(key, "unknown"u8.ToArray());
            world.Age(key, old);
        }

        await world.RunAsync();

        foreach (var key in keys)
        {
            (await world.ObjectExistsAsync(key)).ShouldBeTrue($"unknown key {key} must be left alone");
        }

        world.Spy.KeysOf("delete").ShouldBeEmpty();
        (await world.AuditsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Sweep_HostileListing_NamingAnotherOrgsObject_NeverDeletesIt()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await using var other = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() + TimeSpan.FromHours(1));
        var foreign = await other.SeedAsync(ArtifactState.Ready);
        world.Age(foreign.ObjectKey, world.Clock.GetUtcNow() - TimeSpan.FromHours(72));

        // The key belongs to the other org's live row, through another tenant's connection, so this tenant's rows
        // cannot account for it. A listing that hands it out anyway must not make this tenant delete it.
        world.Spy.Injected.Add(new ListedObject(foreign.ObjectKey, world.Clock.GetUtcNow() - TimeSpan.FromHours(72)));

        await world.RunAsync();

        (await world.ObjectExistsAsync(foreign.ObjectKey)).ShouldBeTrue(
            "a key of another organisation is never an orphan of this tenant, even when the listing names it");
        (await world.AuditsAsync()).ShouldBeEmpty();
        world.Spy.KeysOf("delete").ShouldNotContain(foreign.ObjectKey);
        (await other.RowAsync(foreign.ArtifactId)).ShouldBe((ArtifactState.Ready, (string?)null));
    }
}
