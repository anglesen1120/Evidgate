using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Evidence.Application.Deletion;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The same scheduled scan fired twice enqueues one tenant task per cycle and org, and two workers on the
/// same tenant at once delete each artifact once and write one audit row.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceRetentionConcurrencyTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<PostgresTenancyFixture>, IClassFixture<SeaweedFsStore>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);

    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly SeaweedFsStore _store = store;

    [Fact]
    public async Task RetentionScan_FiredTwice_EnqueuesOneTenantTaskPerOrg()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        await world.SeedArtifactAsync(tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        var scan = new ArtifactTenantScan(
            new ArtifactSweepStore(world.SweepDataSource()),
            world.Services.GetRequiredService<ITaskQueueWriter>());
        var handler = new ArtifactRetentionScanTaskHandler(
            scan, Options.Create(new RetentionJobOptions { Enabled = true, DryRun = false }));
        var payload = new ArtifactRetentionScanPayload("2026-12-23");
        var token = TestContext.Current.CancellationToken;

        await Task.WhenAll(
            Task.Run(() => handler.HandleAsync(payload, null, token).AsTask(), token),
            Task.Run(() => handler.HandleAsync(payload, null, token).AsTask(), token));

        var count = await _fixture.ScalarAsync<long>(
            world.Database,
            "select count(*) from public.task where org_id = "
            + $"'{tenant.Org:D}' and task_type = '{ArtifactSweeps.RetentionTaskType}'");
        count.ShouldBe(1, "the idempotency key makes a second fire of the same cycle a no-op");
    }

    [Fact]
    public async Task TwoWorkersConcurrentlyOnOneTenant_DeleteEachArtifactOnce()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var seeded = new List<SeededArtifact>();
        for (var index = 0; index < 6; index++)
        {
            seeded.Add(await world.SeedArtifactAsync(
                tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now));
        }

        var token = TestContext.Current.CancellationToken;
        await Task.WhenAll(
            Task.Run(() => world.RunRetentionAsync(tenant, Now, cancellationToken: token), token),
            Task.Run(() => world.RunRetentionAsync(tenant, Now, cancellationToken: token), token));

        foreach (var artifact in seeded)
        {
            (await world.StateAsync(tenant, artifact.Id)).ShouldBe("deleted");
            (await world.ObjectExistsAsync(artifact.ObjectKey)).ShouldBeFalse();
            (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, artifact.Id))
                .ShouldBe(1, "only the worker that wins the state predicate writes the audit row");
        }

        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction))
            .ShouldBe(seeded.Count, "no artifact is audited twice across the two workers");
    }
}
