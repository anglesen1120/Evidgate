using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Evidence.Application.Deletion;

/// <summary>One scheduled fire of the retention job.</summary>
internal sealed record ArtifactRetentionScanPayload(string Cycle);

/// <summary>One scheduled fire of the orphan sweeper.</summary>
internal sealed record OrphanSweepScanPayload(string Cycle);

/// <summary>Enqueues one tenant task per organization that holds artifacts, once per scheduled cycle.</summary>
internal sealed class ArtifactTenantScan(ArtifactSweepStore store, ITaskQueueWriter tasks)
{
    /// <summary>
    /// A tenant task. The key carries the cycle and the part, so a second fire, worker or retry inserts nothing.
    /// Payload members are written in the snake case the task serializer reads.
    /// </summary>
    public static TaskEnqueue TenantTask(string taskType, Guid orgId, string cycle, int part, object payload) => new()
    {
        Queue = EvidgateSweeps.MaintenanceQueue,
        TaskType = taskType,
        OrgId = orgId,
        IdempotencyKey = string.Create(CultureInfo.InvariantCulture, $"{taskType}:{orgId:D}:{cycle}:{part}"),
        PayloadJson = JsonSerializer.Serialize(payload),
    };

    public async Task EnqueueAsync(string taskType, string cycle, CancellationToken cancellationToken)
    {
        Guid? after = null;
        while (true)
        {
            var orgs = await store.ListOrgsAsync(after, ArtifactSweeps.OrgBatch, cancellationToken).ConfigureAwait(false);
            foreach (var orgId in orgs)
            {
                await tasks.EnqueueAsync(TenantTask(taskType, orgId, cycle, 0, new { cycle, part = 0 }), cancellationToken)
                    .ConfigureAwait(false);
            }

            if (orgs.Count < ArtifactSweeps.OrgBatch)
            {
                return;
            }

            after = orgs[^1];
        }
    }
}

/// <summary>Platform task of the daily retention fire.</summary>
internal sealed class ArtifactRetentionScanTaskHandler(ArtifactTenantScan scan, IOptions<RetentionJobOptions> options)
    : ITaskHandler<ArtifactRetentionScanPayload>
{
    public string TaskType => ArtifactSweeps.RetentionScanTaskType;

    public bool RequiresTenant => false;

    public async ValueTask HandleAsync(
        ArtifactRetentionScanPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (options.Value.Enabled)
        {
            await scan.EnqueueAsync(ArtifactSweeps.RetentionTaskType, payload.Cycle, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Platform task of the hourly sweeper fire.</summary>
internal sealed class OrphanSweepScanTaskHandler(ArtifactTenantScan scan, IOptions<OrphanSweepOptions> options)
    : ITaskHandler<OrphanSweepScanPayload>
{
    public string TaskType => ArtifactSweeps.OrphanScanTaskType;

    public bool RequiresTenant => false;

    public async ValueTask HandleAsync(
        OrphanSweepScanPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (options.Value.Enabled)
        {
            await scan.EnqueueAsync(ArtifactSweeps.OrphanTaskType, payload.Cycle, cancellationToken).ConfigureAwait(false);
        }
    }
}
