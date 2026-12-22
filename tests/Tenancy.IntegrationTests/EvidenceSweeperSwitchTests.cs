// The sweeper's switches and its secrets: DryRun changes no row, no object and no audit; Enabled=false makes no
// storage call at all; no storage call ever runs inside a tenant transaction; and neither the captured logs nor
// the audit rows carry an object key or a URL.
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.Modules.Evidence.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class EvidenceSweeperSwitchTests(
    PostgresTenancyFixture fixture,
    SeaweedFsStore store,
    TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    private sealed record Work(Seeded Stale, Seeded Lost, Seeded Orphan, Seeded Stuck);

    private static async Task<Work> SeedWorkAsync(EvidenceSweeperWorld world)
    {
        var stale = await world.SeedAsync(
            ArtifactState.PendingUpload, createdAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(25), storeObject: false);
        await world.PutAsync(world.StagingKey(stale.ArtifactId), "partial"u8.ToArray());
        var lost = await world.SeedAsync(ArtifactState.Ready, storeObject: false);
        await world.SeedMarkedAsync(lost.ArtifactId, world.Clock.GetUtcNow() - TimeSpan.FromHours(2));
        var orphan = await world.SeedOrphanObjectAsync(world.Clock.GetUtcNow() - TimeSpan.FromHours(49));
        var stuck = await world.SeedAsync(
            ArtifactState.PendingDelete,
            createdAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(4),
            updatedAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(2));
        return new Work(stale, lost, orphan, stuck);
    }

    private static async Task<Seeded> WitnessAsync(EvidenceSweeperWorld world) =>
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() + TimeSpan.FromHours(1));

    [Fact]
    public async Task Sweep_DryRun_ChangesNoRowNoObjectAndNoAudit()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await WitnessAsync(world);
        var work = await SeedWorkAsync(world);
        var absentAt = (await world.AbsentAtAsync(work.Lost.ArtifactId)).ShouldNotBeNull();

        await world.RunAsync(dryRun: true);

        (await world.RowAsync(work.Stale.ArtifactId)).ShouldBe((ArtifactState.PendingUpload, (string?)null));
        (await world.ObjectExistsAsync(world.StagingKey(work.Stale.ArtifactId))).ShouldBeTrue();
        (await world.RowAsync(work.Lost.ArtifactId)).ShouldBe((ArtifactState.Ready, (string?)null));
        (await world.AbsentAtAsync(work.Lost.ArtifactId)).ShouldBe(absentAt);
        (await world.ObjectExistsAsync(work.Orphan.ObjectKey)).ShouldBeTrue();
        (await world.RowAsync(work.Stuck.ArtifactId)).ShouldBe((ArtifactState.PendingDelete, (string?)null));
        (await world.ObjectExistsAsync(work.Stuck.ObjectKey)).ShouldBeTrue();
        (await world.AuditsAsync()).ShouldBeEmpty();
        world.Spy.Count("delete").ShouldBe(0, "a dry run deletes nothing");
        world.Spy.Count("list").ShouldBeGreaterThan(0, "a dry run still reads the store");
    }

    [Fact]
    public async Task Sweep_Disabled_MakesNoStorageCall()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await WitnessAsync(world);
        var work = await SeedWorkAsync(world);

        await world.RunAsync(enabled: false);

        world.Spy.Calls.ShouldBeEmpty("Enabled=false returns before any storage call");
        (await world.RowAsync(work.Stale.ArtifactId)).ShouldBe((ArtifactState.PendingUpload, (string?)null));
        (await world.RowAsync(work.Lost.ArtifactId)).ShouldBe((ArtifactState.Ready, (string?)null));
        (await world.RowAsync(work.Stuck.ArtifactId)).ShouldBe((ArtifactState.PendingDelete, (string?)null));
        (await world.AuditsAsync()).ShouldBeEmpty();
        world.Tasks.Enqueued.ShouldBeEmpty();
    }

    [Fact]
    public async Task Sweep_NoStorageCallRunsInsideATenantTransaction()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await WitnessAsync(world);
        var work = await SeedWorkAsync(world);

        await world.RunAsync();

        world.Spy.ScopeViolations.ShouldBeEmpty("every storage call runs with no tenant scope open");
        world.Spy.Calls.Select(call => call.Op).Distinct().ShouldContain("list");
        world.Spy.Calls.Select(call => call.Op).Distinct().ShouldContain("head");
        world.Spy.Calls.Select(call => call.Op).Distinct().ShouldContain("delete");
        (await world.RowAsync(work.Stuck.ArtifactId)).ShouldBe((ArtifactState.Deleted, (string?)null));
    }

    [Fact]
    public async Task Sweep_FailuresInTheStore_LeaveNoKeyOrUrlInLogsOrAudit()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await WitnessAsync(world);
        var work = await SeedWorkAsync(world);
        world.Spy.Fault = (op, key) =>
            (op == "delete" && key == work.Stuck.ObjectKey) || (op == "delete" && key == world.StagingKey(work.Stale.ArtifactId))
                ? EvidenceSweeperStorageSpy.Refusal(op)
                : null;

        await world.RunAsync();

        var logs = world.Logs.SelectMany(entry => entry.Texts).ToList();
        logs.ShouldNotBeEmpty();
        foreach (var text in logs)
        {
            foreach (var secret in WorldSecrets(world, work))
            {
                text.ShouldNotContain(secret, Case.Sensitive);
            }
        }

        var audit = await world.AuditTextAsync();
        foreach (var secret in WorldSecrets(world, work))
        {
            audit.ShouldNotContain(secret, Case.Sensitive);
        }

        var emitted = string.Join('\n', logs);
        emitted.ShouldContain("HTTP 500", Case.Sensitive, "the refusal is reported without naming the object");
    }

    private IEnumerable<string> WorldSecrets(EvidenceSweeperWorld world, Work work) =>
    [
        work.Stale.ObjectKey,
        world.StagingKey(work.Stale.ArtifactId),
        work.Lost.ObjectKey,
        work.Orphan.ObjectKey,
        work.Stuck.ObjectKey,
        store.Endpoint,
        "://",
        store.AccessKey,
        store.SecretKey,
    ];
}
