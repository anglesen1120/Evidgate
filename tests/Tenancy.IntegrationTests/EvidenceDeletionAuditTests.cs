using System.Reflection;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Evidence.Application.Deletion;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Every repair and deletion path of the retention job and the orphan sweeper writes its audit row, every object key
/// the sweeper's storage spy saw deleted maps to an audit row, and the two owner functions record their platform sweep
/// audit rows. The path table is checked by reflection so a new mutating statement or audit action fails here first.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceDeletionAuditTests(
    PostgresTenancyFixture fixture,
    SeaweedFsStore store,
    TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    private static readonly Dictionary<string, string> MappedMutatingStatements = new(StringComparer.Ordinal)
    {
        ["MarkDue"] = "retention transition ready -> pending_delete; audited when MarkDeleted moves it to deleted",
        ["MarkDeleted"] = "ObjectDeletedAction by retention delete and sweeper stuck-deletion redrive",
        ["RejectStaleUploads"] = "RejectedBySweepAction by the sweeper's stale-upload reject",
        ["RejectMissing"] = "RejectedBySweepAction by the sweeper's missing-object reject",
        ["ClearAbsent"] = "marker only: no state change and no audit row of its own",
        ["MarkAbsent"] = "marker only: no state change and no audit row of its own",
    };

    private static readonly Dictionary<string, string> MappedAuditActions = new(StringComparer.Ordinal)
    {
        ["ObjectDeletedAction"] = "retention delete and sweeper stuck pending_delete redrive",
        ["RejectedBySweepAction"] = "sweeper stale-upload and missing-object rejects",
        ["SweptOrphanAction"] = "sweeper orphan-object delete",
    };

    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly SeaweedFsStore _store = store;

    private readonly TenancyHostPool _hosts = hosts;

    [Fact]
    public async Task Audit_RetentionDeletePath_WritesAuditRow()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var seeded = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = DateTimeOffset.UtcNow.AddDays(-15) }, DateTimeOffset.UtcNow);

        await world.RunRetentionAsync(tenant, DateTimeOffset.UtcNow);

        (await world.StateAsync(tenant, seeded.Id)).ShouldBe("deleted");
        (await world.ObjectExistsAsync(seeded.ObjectKey)).ShouldBeFalse();
        (await world.AuditRowsAsync(tenant, ArtifactSweeps.ObjectDeletedAction))
            .ShouldBe([$"system|system|artifact|{seeded.Id:D}"]);
    }

    private static readonly string[] WritingVerbs = ["update ", "delete from ", "insert into "];

    [Fact]
    public async Task Audit_SweepRepairPaths_WriteAuditRow()
    {
        var mutating = typeof(ArtifactSweepSql)
            .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (field.Name, Sql: (string)field.GetRawConstantValue()!))
            .Where(statement => WritingVerbs
                .Any(verb => statement.Sql.Contains(verb, StringComparison.OrdinalIgnoreCase)))
            .Select(statement => statement.Name)
            .ToList();
        mutating.ShouldBe(MappedMutatingStatements.Keys, ignoreOrder: true);

        var actions = typeof(ArtifactSweeps)
            .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string)
                && field.Name.EndsWith("Action", StringComparison.Ordinal))
            .ToList();
        actions.Select(field => field.Name).ShouldBe(MappedAuditActions.Keys, ignoreOrder: true);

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

        await world.RunAsync();

        var audits = await world.AuditsAsync();
        audits.ShouldContain(
            $"{ArtifactSweeps.RejectedBySweepAction}|artifact|{stale.ArtifactId:D}|system/system|{ArtifactFailureCode.UploadExpired}");
        audits.ShouldContain(
            $"{ArtifactSweeps.RejectedBySweepAction}|artifact|{lost.ArtifactId:D}|system/system|{ArtifactFailureCode.ObjectMissing}");
        audits.ShouldContain(
            $"{ArtifactSweeps.SweptOrphanAction}|artifact|{orphan.ArtifactId:D}|system/system|");
        audits.ShouldContain(
            $"{ArtifactSweeps.ObjectDeletedAction}|artifact|{stuck.ArtifactId:D}|system/system|");

        foreach (var field in actions)
        {
            var action = (string)field.GetRawConstantValue()!;
            audits.ShouldContain(
                audit => audit.StartsWith(action + "|", StringComparison.Ordinal),
                customMessage: $"the mapped path {MappedAuditActions[field.Name]} writes an audit row");
        }

        var auditedIds = audits
            .Select(row => row.Split('|')[2])
            .ToHashSet(StringComparer.Ordinal);
        var deletedFinalKeys = 0;
        foreach (var key in world.Spy.KeysOf("delete"))
        {
            if (!ArtifactKeyMinter.TryParse(key, world.Org, out var artifactId))
            {
                key.ShouldStartWith(
                    "pending/",
                    customMessage: "only staging keys may be deleted without an artifact audit row");
                continue;
            }

            deletedFinalKeys++;
            auditedIds.ShouldContain(
                artifactId.ToString("D"),
                customMessage: $"the deleted key {key} has an audit row");
        }

        deletedFinalKeys.ShouldBeGreaterThan(0, "the scenario deleted at least one final artifact object");
        (await world.ObjectExistsAsync(stagingKey)).ShouldBeFalse();
    }

    [Fact]
    public async Task Audit_TenantScanAndMetadataPurge_WritePlatformSweepAuditRows()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var asOf = DateTimeOffset.UtcNow;
        await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed
            {
                State = "deleted",
                CreatedAt = asOf.AddDays(-120),
                StoreObject = false,
            },
            asOf);
        var tasks = world.Services.GetRequiredService<ITaskQueueWriter>();
        var scan = new ArtifactTenantScan(new ArtifactSweepStore(world.SweepDataSource()), tasks);
        var token = TestContext.Current.CancellationToken;
        var retentionHandler = new ArtifactRetentionScanTaskHandler(
            scan, Options.Create(new RetentionJobOptions { Enabled = true, DryRun = false }));
        var sweepHandler = new OrphanSweepScanTaskHandler(
            scan, Options.Create(new OrphanSweepOptions { Enabled = true, DryRun = false }));

        await retentionHandler.HandleAsync(new ArtifactRetentionScanPayload("2026-12-23"), null, token);
        await sweepHandler.HandleAsync(new OrphanSweepScanPayload("2026-12-23T03"), null, token);
        await world.PurgeMetadataAsync(tenant.Org, 90, asOf, 500, dryRun: false);

        var rows = await world.CatalogLinesAsync(
            "select action || '|' || actor from public.platform_sweep_audit order by created_at, id");
        rows.Count(row => row == "artifact.sweep_tenants|evidgate_worker_sched").ShouldBe(
            2, "the retention scan and the sweep scan each list tenants through the owner function");
        rows.Count(row => row == "artifact.metadata_purge|evidgate_worker_sched").ShouldBe(
            1, "the metadata purge appends its own platform sweep audit row");
    }
}
