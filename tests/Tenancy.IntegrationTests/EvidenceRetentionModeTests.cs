using Evidgate.Modules.Evidence.Application.Deletion;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// DryRun reports and changes no row, no object and no tenant audit row; Enabled=false returns before any
/// storage call or write.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceRetentionModeTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<PostgresTenancyFixture>, IClassFixture<SeaweedFsStore>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);

    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly SeaweedFsStore _store = store;

    [Fact]
    public async Task DryRun_ChangesNoRowNoObjectAndNoAuditRow()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var expired = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        var pending = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed
            {
                State = "pending_delete",
                FailureCode = "secret_rejected",
                CreatedAt = Now,
            },
            Now);
        var oldDeleted = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed
            {
                State = "deleted",
                CreatedAt = Now.AddDays(-200),
                StoreObject = false,
            },
            Now);
        await world.SeedMaskingEventAsync(tenant, oldDeleted.Id);
        var storage = new RetentionFaultStorage(world.Storage);

        await world.RunRetentionAsync(
            tenant,
            Now,
            new RetentionRun
            {
                Storage = storage,
                Options = new RetentionJobOptions { Enabled = true, DryRun = true },
            });

        storage.Total.ShouldBe(0, "a dry run never calls the object store");
        (await world.StateAsync(tenant, expired.Id)).ShouldBe("ready");
        (await world.ObjectExistsAsync(expired.ObjectKey)).ShouldBeTrue();
        (await world.StateAsync(tenant, pending.Id)).ShouldBe("pending_delete");
        (await world.ObjectExistsAsync(pending.ObjectKey)).ShouldBeTrue();
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction)).ShouldBe(0);
        (await world.CatalogLinesAsync(
            $"select count(*)::text from public.audit_log where org_id = '{tenant.Org:D}'"))
            .ShouldBe(["0"], "a dry run appends no tenant audit row");
        (await world.RowExistsAsync(tenant, oldDeleted.Id)).ShouldBeTrue();
        (await world.MaskingEventCountAsync(oldDeleted.Id)).ShouldBe(1);
        (await _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.task where org_id = '{tenant.Org:D}'"))
            .ShouldBe(0, "a dry run enqueues no continuation");

        var audit = await world.CatalogLinesAsync(
            "select action || '|' || removed from public.platform_sweep_audit order by created_at, id");
        audit.ShouldBe(["artifact.metadata_purge|0"]);
    }

    [Fact]
    public async Task EnabledFalse_MakesZeroStorageCallsAndChangesNothing()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var expired = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        var pending = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed
            {
                State = "pending_delete",
                FailureCode = "secret_rejected",
                CreatedAt = Now,
            },
            Now);
        var storage = new RetentionFaultStorage(world.Storage);

        await world.RunRetentionAsync(
            tenant,
            Now,
            new RetentionRun
            {
                Storage = storage,
                Options = new RetentionJobOptions { Enabled = false, DryRun = false },
            });

        storage.Total.ShouldBe(0);
        storage.Deletes.ShouldBe(0);
        storage.Heads.ShouldBe(0);
        (await world.StateAsync(tenant, expired.Id)).ShouldBe("ready");
        (await world.ObjectExistsAsync(expired.ObjectKey)).ShouldBeTrue();
        (await world.StateAsync(tenant, pending.Id)).ShouldBe("pending_delete");
        (await world.ObjectExistsAsync(pending.ObjectKey)).ShouldBeTrue();
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction)).ShouldBe(0);
        (await world.CatalogLinesAsync("select count(*)::text from public.platform_sweep_audit"))
            .ShouldBe(["0"], "the disabled job does not even read the owner functions");
    }
}
