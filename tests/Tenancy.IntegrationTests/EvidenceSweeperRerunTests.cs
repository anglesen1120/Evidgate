using Evidgate.Modules.Evidence.Application.Deletion;
using Evidgate.Modules.Evidence.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The sweeper after one of its deletes is refused half way: the first pass leaves that object open, the next pass
/// repairs it and writes its missing audit row, and a third pass changes no row, object or audit.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceSweeperRerunTests(
    PostgresTenancyFixture fixture,
    SeaweedFsStore store,
    TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly SeaweedFsStore _store = store;

    private readonly TenancyHostPool _hosts = hosts;

    [Fact]
    public async Task Sweep_Rerun_ConvergesAcrossAllClasses()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(_fixture, _store, _hosts);
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() + TimeSpan.FromHours(1));
        var stale = await world.SeedAsync(
            ArtifactState.PendingUpload,
            createdAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(25),
            storeObject: false);
        var stagingKey = world.StagingKey(stale.ArtifactId);
        await world.PutAsync(stagingKey, "partial"u8.ToArray());
        var stuck = await world.SeedAsync(
            ArtifactState.PendingDelete,
            createdAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(4),
            updatedAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(2));
        var orphan = await world.SeedOrphanObjectAsync(world.Clock.GetUtcNow() - TimeSpan.FromHours(49));
        var lost = await world.SeedAsync(ArtifactState.Ready, storeObject: false);
        await world.SeedMarkedAsync(lost.ArtifactId, world.Clock.GetUtcNow() - TimeSpan.FromMinutes(50));

        // The first staging delete goes through; the second delete (the stuck pending_delete) is refused.
        var deletes = 0;
        world.Spy.Fault = (op, _) =>
            op == "delete" && ++deletes == 2 ? EvidenceSweeperStorageSpy.Refusal("delete") : null;

        await world.RunAsync();

        (await world.RowAsync(stale.ArtifactId)).ShouldBe((ArtifactState.Rejected, ArtifactFailureCode.UploadExpired));
        (await world.ObjectExistsAsync(stagingKey)).ShouldBeFalse("the stale upload's staging object was deleted");
        (await world.RowAsync(stuck.ArtifactId)).ShouldBe((ArtifactState.PendingDelete, (string?)null));
        (await world.ObjectExistsAsync(stuck.ObjectKey)).ShouldBeTrue();
        (await world.ObjectExistsAsync(orphan.ObjectKey)).ShouldBeFalse("the orphan object was deleted");
        (await world.RowAsync(lost.ArtifactId)).ShouldBe((ArtifactState.Rejected, ArtifactFailureCode.ObjectMissing));
        var auditsAfterHalf = await world.AuditsAsync();
        auditsAfterHalf.Count.ShouldBe(3, "stale reject, orphan delete and missing-object reject; the stuck delete is not audited yet");
        auditsAfterHalf.ShouldContain(
            $"{ArtifactSweeps.SweptOrphanAction}|artifact|{orphan.ArtifactId:D}|system/system|");
        auditsAfterHalf.ShouldNotContain(audit => audit.StartsWith(ArtifactSweeps.ObjectDeletedAction, StringComparison.Ordinal));

        world.Spy.Fault = null;
        await world.RunAsync();

        (await world.RowAsync(stuck.ArtifactId)).ShouldBe((ArtifactState.Deleted, (string?)null));
        (await world.ObjectExistsAsync(stuck.ObjectKey)).ShouldBeFalse();
        var auditsAfterSecond = await world.AuditsAsync();
        auditsAfterSecond.Count.ShouldBe(4, "the stuck pending_delete added its deletion record");
        auditsAfterSecond.ShouldContain(
            $"{ArtifactSweeps.ObjectDeletedAction}|artifact|{stuck.ArtifactId:D}|system/system|");

        var rows = await ArtifactRowsAsync(world);
        var audits = auditsAfterSecond.ToArray();
        var objects = await ObjectStatesAsync(world, [stagingKey, stuck.ObjectKey, orphan.ObjectKey]);

        await world.RunAsync();

        (await ArtifactRowsAsync(world)).ShouldBe(rows, "the third run changes no artifact row");
        (await world.AuditsAsync()).ShouldBe(audits, "the third run writes no additional audit row");
        (await ObjectStatesAsync(world, [stagingKey, stuck.ObjectKey, orphan.ObjectKey]))
            .ShouldBe(objects, "the third run changes no object");
    }

    private async Task<IReadOnlyList<string>> ArtifactRowsAsync(EvidenceSweeperWorld world) =>
        await _fixture.ColumnAsync<string>(
            world.Database,
            "select row_to_json(a)::text from public.artifact a "
            + $"where a.org_id = '{world.Org:D}' order by a.id");

    private static async Task<IReadOnlyList<string>> ObjectStatesAsync(EvidenceSweeperWorld world, IReadOnlyList<string> keys)
    {
        var states = new List<string>();
        foreach (var key in keys)
        {
            states.Add($"{key}={await world.ObjectExistsAsync(key)}");
        }

        return states;
    }
}
