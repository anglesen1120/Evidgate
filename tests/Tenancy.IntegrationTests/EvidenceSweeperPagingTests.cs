// The sweeper's page budget: one task reads at most ten listing pages, then hands the rest on as a continuation
// task carrying the cycle, part, staging flag and last key. The continuation resumes after that key and finishes
// the prefix, deleting an orphan that lies past the cap, without enqueueing another part.
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Evidence.Application.Deletion;
using Evidgate.Modules.Evidence.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class EvidenceSweeperPagingTests(
    PostgresTenancyFixture fixture,
    SeaweedFsStore store,
    TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    private const string Cycle = "2026-12-23T03";
    private const int PrefixKeys = 10_050;

    [Fact]
    public async Task Sweep_MoreThanThePageCap_EnqueuesContinuationAndResumesPastIt()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() + TimeSpan.FromHours(1));
        var orphan = await world.SeedOrphanObjectAsync(world.Clock.GetUtcNow() - TimeSpan.FromHours(49));
        var keys = Enumerable.Range(0, PrefixKeys)
            .Select(index => $"org/{world.Org:D}/a/{index:D6}")
            .Append(orphan.ObjectKey)
            .Concat(Enumerable.Range(0, 450).Select(index => $"org/{world.Org:D}/z/{index:D6}"))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        world.Spy.ListOverride = (prefix, startAfter, maxKeys) => Page(world, keys, prefix, startAfter, maxKeys);

        await world.RunAsync();

        (await world.ObjectExistsAsync(orphan.ObjectKey)).ShouldBeTrue("the orphan is past the ten-page cap");
        world.Spy.Calls.Count(call => call.Op == "list" && call.Key == $"org/{world.Org:D}/").ShouldBe(10);
        var continuation = world.Tasks.Single();
        continuation.TaskType.ShouldBe(ArtifactSweeps.OrphanTaskType);
        continuation.Queue.ShouldBe(EvidgateSweeps.MaintenanceQueue);
        continuation.OrgId.ShouldBe(world.Org);
        continuation.IdempotencyKey.ShouldBe($"{ArtifactSweeps.OrphanTaskType}:{world.Org:D}:{Cycle}:1");

        var payload = EvidenceSweeperWorld.Continuation(continuation);
        payload.ShouldBe(new OrphanSweepPayload(Cycle, 1, false, keys[9999]));

        world.Tasks.Enqueued.Clear();
        world.Spy.Calls.Clear();
        await world.RunPartAsync(payload);

        (await world.ObjectExistsAsync(orphan.ObjectKey)).ShouldBeFalse("the continuation resumes after the last key");
        world.Tasks.Enqueued.ShouldBeEmpty("the walk reached the end of both prefixes");
        world.Spy.Calls.Count(call => call.Op == "list" && call.Key == $"pending/{world.Org:D}/").ShouldBe(1);
        (await world.AuditsAsync()).ShouldBe(
            [$"artifact.swept_orphan|artifact|{orphan.ArtifactId:D}|system/system|"]);
    }

    [Fact]
    public async Task Sweep_ListsWithTheOneThousandKeyPageSize()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() + TimeSpan.FromHours(1));
        var sizes = new List<int>();
        world.Spy.ListOverride = (prefix, startAfter, maxKeys) =>
        {
            sizes.Add(maxKeys);
            return new ObjectListPage([], false);
        };

        await world.RunAsync();

        sizes.ShouldNotBeEmpty("the sweep listed both prefixes");
        sizes.ShouldAllBe(size => size == 1000);
    }

    private static ObjectListPage Page(
        EvidenceSweeperWorld world,
        List<string> keys,
        string prefix,
        string? startAfter,
        int maxKeys)
    {
        if (!string.Equals(prefix, $"org/{world.Org:D}/", StringComparison.Ordinal))
        {
            return new ObjectListPage([], false);
        }

        var from = startAfter is null
            ? 0
            : keys.Count(key => string.CompareOrdinal(key, startAfter) <= 0);
        var page = keys.Skip(from).Take(maxKeys)
            .Select(key => new ListedObject(key, world.Clock.GetUtcNow()))
            .ToList();
        return new ObjectListPage(page, from + page.Count < keys.Count);
    }
}
