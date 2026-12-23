using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Every storage call of the retention job happens with no tenant scope and no database transaction open,
/// and the due and pending reads can be served by the partial indexes migration 0153 added.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceRetentionScopeTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<SeaweedFsStore>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);

    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly SeaweedFsStore _store = store;

    [Fact]
    public async Task StorageCalls_RunWithNoTenantScopeAndNoOpenTransaction()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var seeded = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        var accessor = world.Services.GetRequiredService<ITenantScopeAccessor>();
        var checkedCalls = 0;

        async Task BeforeCallAsync()
        {
            accessor.Current.ShouldBeNull(
                "the delete and its HEAD must run outside any tenant scope, as the scan's P5 rule does");
            var openTransaction = await _fixture.ScalarAsync<long>(
                world.Database,
                """
                select count(*)
                  from pg_stat_activity
                 where datname = current_database()
                   and usename = 'evidgate_app'
                   and state like 'idle in transaction%'
                """);
            openTransaction.ShouldBe(0, "no database transaction is open while the object store is called");
            checkedCalls++;
        }

        var storage = new RetentionFaultStorage(world.Storage, BeforeCallAsync);
        await world.RunRetentionAsync(tenant, Now, new RetentionRun { Storage = storage });

        storage.Deletes.ShouldBe(1);
        storage.Heads.ShouldBe(3, "two canary probes (newest and oldest) and the verifying HEAD after the delete");
        checkedCalls.ShouldBe(storage.Total, "every storage call ran the scope and transaction assertion");
        (await world.StateAsync(tenant, seeded.Id)).ShouldBe("deleted");
    }

    [Fact]
    public async Task DueAndPendingReads_CanUseThePartialIndexes()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        await world.SeedBulkAsync(tenant, rejected: 1500, ready: 40, pendingDelete: 30);

        var duePlan = string.Join(
            Environment.NewLine,
            await world.ExplainAsync(
                tenant.Org,
                EvidenceRetentionWorld.DueSqlFor(tenant.Org, Now, 14)));
        duePlan.ShouldNotContain("Seq Scan on artifact");
        var dueUsesPartialReadyIndex =
            duePlan.Contains("artifact_ready_created_idx", StringComparison.Ordinal)
            || duePlan.Contains("artifact_ready_key_idx", StringComparison.Ordinal)
            || duePlan.Contains("artifact_expiry_idx", StringComparison.Ordinal);
        dueUsesPartialReadyIndex.ShouldBeTrue(
            $"the due read must use a partial ready index; plan was:{Environment.NewLine}{duePlan}");
        duePlan.ShouldContain("task_open_org_idx");

        var pendingPlan = string.Join(
            Environment.NewLine,
            await world.ExplainAsync(
                tenant.Org,
                EvidenceRetentionWorld.PendingSqlFor(tenant.Org)));
        pendingPlan.ShouldContain("artifact_pending_delete_idx");
        pendingPlan.ShouldNotContain("Seq Scan on artifact");
    }
}
