// The missing-object half of the sweeper: a ready row whose object the page did not list is HEADed. An absent answer
// sets the marker the first time; only a sweep at least 45 minutes after the first one rejects the row as
// object_missing. A present answer clears the marker, and a HEAD error is never an absence. The canary runs first,
// so every case keeps a witness ready object that the store really holds.
using Evidgate.Modules.Evidence.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class EvidenceSweeperMissingObjectTests(
    PostgresTenancyFixture fixture,
    SeaweedFsStore store,
    TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    /// <summary>A ready row with its bytes in the store: the canary's newest key finds it present.</summary>
    private static async Task<Seeded> WitnessAsync(EvidenceSweeperWorld world) =>
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() + TimeSpan.FromHours(1));

    [Fact]
    public async Task Sweep_MissingObject_MarksFirstSightingThenRejectsOnlyAfterFortyFiveMinutes()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await WitnessAsync(world);
        var firstSighting = world.Clock.GetUtcNow();
        var lost = await world.SeedAsync(ArtifactState.Ready, storeObject: false);

        await world.RunAsync();

        (await world.RowAsync(lost.ArtifactId)).ShouldBe((ArtifactState.Ready, (string?)null));
        (await world.AbsentAtAsync(lost.ArtifactId)).ShouldNotBeNull().ShouldBe(
            firstSighting.ToUniversalTime(), TimeSpan.FromMicroseconds(1));
        (await world.AuditsAsync()).ShouldBeEmpty();

        world.Advance(TimeSpan.FromMinutes(44));
        await world.RunAsync();

        (await world.RowAsync(lost.ArtifactId)).ShouldBe(
            (ArtifactState.Ready, (string?)null), "the second sighting must be at least 45 minutes after the first");

        world.Advance(TimeSpan.FromMinutes(2));
        await world.RunAsync();

        (await world.RowAsync(lost.ArtifactId)).ShouldBe((ArtifactState.Rejected, ArtifactFailureCode.ObjectMissing));
        (await world.AuditsAsync()).ShouldBe(
            [$"artifact.sweep_rejected|artifact|{lost.ArtifactId:D}|system/system|object_missing"]);
    }

    [Fact]
    public async Task Sweep_ObjectReturns_ClearsTheMarker()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await WitnessAsync(world);
        var lost = await world.SeedAsync(ArtifactState.Ready, storeObject: false);

        await world.RunAsync();
        (await world.AbsentAtAsync(lost.ArtifactId)).ShouldNotBeNull();

        await world.PutAsync(lost.ObjectKey, "back"u8.ToArray());
        world.Advance(TimeSpan.FromMinutes(50));
        await world.RunAsync();

        (await world.RowAsync(lost.ArtifactId)).ShouldBe((ArtifactState.Ready, (string?)null));
        (await world.AbsentAtAsync(lost.ArtifactId)).ShouldBeNull("a present object clears the absence marker");
        (await world.AuditsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Sweep_HeadError_IsNotAbsence()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await WitnessAsync(world);
        var lost = await world.SeedAsync(ArtifactState.Ready, storeObject: false);
        world.Spy.Fault = (op, key) => op == "head" && key == lost.ObjectKey
            ? EvidenceSweeperStorageSpy.Refusal("head")
            : null;

        await world.RunAsync();

        (await world.RowAsync(lost.ArtifactId)).ShouldBe((ArtifactState.Ready, (string?)null));
        (await world.AbsentAtAsync(lost.ArtifactId)).ShouldBeNull("a HEAD error is never read as absence");
        (await world.AuditsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Sweep_OrganisationWithNoPresentReadyObject_RejectsNothing()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        var first = world.Clock.GetUtcNow() - TimeSpan.FromMinutes(50);
        var lost = await world.SeedAsync(ArtifactState.Ready, createdAt: first, storeObject: false);

        // Already marked as absent once: a trusted store would reject it on this sighting.
        await fixture.ExecuteAsync(
            world.Database,
            $"update public.artifact set object_absent_at = '{first.UtcDateTime:yyyy-MM-ddTHH:mm:ss.ffffff}Z' where id = '{lost.ArtifactId:D}'");

        await world.RunAsync();

        (await world.RowAsync(lost.ArtifactId)).ShouldBe(
            (ArtifactState.Ready, (string?)null), "an org whose every ready object is absent is never trusted to reject");
        (await world.AuditsAsync()).ShouldBeEmpty();
        world.Spy.Count("delete").ShouldBe(0);
    }
}
