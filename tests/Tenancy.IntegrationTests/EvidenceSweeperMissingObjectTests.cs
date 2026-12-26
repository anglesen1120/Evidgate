// The missing-object half of the sweeper: a ready row whose object the page did not list is HEADed. An absent answer
// sets the marker the first time; only a sweep at least 45 minutes after the first one rejects the row as
// object_missing. A present answer clears the marker, and a HEAD error is never an absence. The canary runs first,
// so every case keeps a witness ready object that the store really holds.
using Evidgate.Modules.Evidence.Application.Deletion;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Orchestrator.Contracts;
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
    public async Task Sweep_RejectedRunFile_AsksTheRunForANewRevisionOnlyOnceItIsRejected()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await WitnessAsync(world);
        await world.SeedAsync(ArtifactState.Ready, storeObject: false);
        var requests = $"select count(*) from public.outbox where task_type = '{RunReconcileContract.OutboxTaskType}' "
            + $"and idempotency_key like 'orchestrator:run:{world.RunId:D}:reconcile:late:%:0'";

        await world.RunAsync();
        (await fixture.ScalarAsync<long>(world.Database, requests)).ShouldBe(0L);
        world.Advance(TimeSpan.FromMinutes(46));
        await world.RunAsync();

        (await fixture.ScalarAsync<long>(world.Database, requests)).ShouldBe(1L);
    }

    [Fact]
    public async Task Sweep_OldRowsMissingWhileNewUploadsArrive_ChangesNothing()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await WitnessAsync(world);
        var lost = new List<Seeded>();
        for (var index = 0; index <= ArtifactSweeps.CanaryRows; index++)
        {
            lost.Add(await world.SeedAsync(
                ArtifactState.Ready,
                createdAt: world.Clock.GetUtcNow() - TimeSpan.FromDays(10),
                storeObject: false));
        }

        await world.RunAsync();

        foreach (var row in lost)
        {
            (await world.AbsentAtAsync(row.ArtifactId)).ShouldBeNull("the oldest evidence is not in this store");
        }

        (await world.AuditsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Sweep_MoreMissingRowsThanTheCeiling_RejectsNone()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await WitnessAsync(world);
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() - TimeSpan.FromDays(400));
        var lost = new List<Seeded>();
        for (var index = 0; index <= ArtifactSweeps.MissingRejectionCeiling; index++)
        {
            var row = await world.SeedAsync(
                ArtifactState.Ready,
                createdAt: world.Clock.GetUtcNow() - TimeSpan.FromDays(10),
                storeObject: false);
            await world.SeedMarkedAsync(row.ArtifactId, world.Clock.GetUtcNow() - TimeSpan.FromHours(1));
            lost.Add(row);
        }

        await world.RunAsync();

        (await world.AuditsAsync()).ShouldBeEmpty("every one of these would be rejected below the ceiling");
        (await world.RowAsync(lost[0].ArtifactId)).ShouldBe((ArtifactState.Ready, (string?)null));
    }

    [Fact]
    public async Task Sweep_ObjectThatReturnsAfterRejection_IsNeverDeleted()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await WitnessAsync(world);
        var lost = await world.SeedAsync(ArtifactState.Ready, storeObject: false);
        await world.SeedMarkedAsync(lost.ArtifactId, world.Clock.GetUtcNow() - TimeSpan.FromHours(1));
        await world.RunAsync();
        (await world.RowAsync(lost.ArtifactId)).ShouldBe((ArtifactState.Rejected, ArtifactFailureCode.ObjectMissing));

        await world.PutAsync(lost.ObjectKey, "back"u8.ToArray());
        world.Age(lost.ObjectKey, world.Clock.GetUtcNow() - TimeSpan.FromHours(49));
        await world.RunAsync();

        (await world.ObjectExistsAsync(lost.ObjectKey)).ShouldBeTrue("the bytes of rejected evidence can still be recovered");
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

    [Fact]
    public async Task Sweep_MissingObjectBoundary_SecondSightingNeedsFortyFiveMinutes()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await WitnessAsync(world);
        var lost = await world.SeedAsync(ArtifactState.Ready, storeObject: false);

        await world.RunAsync();
        world.Advance(TimeSpan.FromMinutes(44) + TimeSpan.FromSeconds(59));
        await world.RunAsync();

        (await world.RowAsync(lost.ArtifactId)).ShouldBe(
            (ArtifactState.Ready, (string?)null), "44 m 59 s after the first sighting is one second short of 45 minutes");

        world.Advance(TimeSpan.FromSeconds(2));
        await world.RunAsync();

        (await world.RowAsync(lost.ArtifactId)).ShouldBe((ArtifactState.Rejected, ArtifactFailureCode.ObjectMissing));
        (await world.AuditsAsync()).ShouldBe(
            [$"artifact.sweep_rejected|artifact|{lost.ArtifactId:D}|system/system|object_missing"]);
    }

    [Fact]
    public async Task Sweep_FiveNewestReadyObjectsAllMissing_FailsTheCanaryEvenWhenOlderOneIsPresent()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        var older = await world.SeedAsync(
            ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(2));
        var newer = new List<Seeded>();
        for (var index = 0; index < 5; index++)
        {
            var row = await world.SeedAsync(
                ArtifactState.Ready,
                createdAt: world.Clock.GetUtcNow() + TimeSpan.FromMinutes(index + 1),
                storeObject: false);
            await world.SeedMarkedAsync(row.ArtifactId, world.Clock.GetUtcNow() - TimeSpan.FromHours(2));
            newer.Add(row);
        }

        await world.RunAsync();

        (await world.RowAsync(older.ArtifactId)).ShouldBe((ArtifactState.Ready, (string?)null));
        (await world.ObjectExistsAsync(older.ObjectKey)).ShouldBeTrue();
        foreach (var row in newer)
        {
            (await world.RowAsync(row.ArtifactId)).ShouldBe(
                (ArtifactState.Ready, (string?)null), "the five newest ready objects are all absent, so the canary fails");
        }

        (await world.AuditsAsync()).ShouldBeEmpty();
    }
}
