using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Application.Deletion;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Evidence.Application.StorageUsage;

/// <summary>One scheduled fire of the storage roll-up scan.</summary>
internal sealed record StorageUsageScanPayload(string Cycle);

/// <summary>One tenant's part of a cycle: enqueues one task per project.</summary>
internal sealed record StorageUsageOrgPayload(string Cycle);

/// <summary>One project's roll-up: the missing days of the window, oldest first.</summary>
internal sealed record StorageUsageProjectPayload(string Cycle, Guid ProjectId);

/// <summary>Platform task of the daily storage roll-up: one tenant task per org that holds artifacts.</summary>
internal sealed class StorageUsageScanTaskHandler(
    ArtifactTenantScan scan,
    IOptions<StorageUsageOptions> options) : ITaskHandler<StorageUsageScanPayload>
{
    public string TaskType => StorageUsageSweeps.ScanTaskType;

    public bool RequiresTenant => false;

    public async ValueTask HandleAsync(
        StorageUsageScanPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (options.Value.Enabled)
        {
            await scan.EnqueueAsync(StorageUsageSweeps.OrgTaskType, payload.Cycle, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Enqueues one project task per project holding artifacts, keyed by org, project and cycle.</summary>
internal sealed class StorageUsageOrgTaskHandler(
    ITenantScopeFactory scopes,
    StorageUsageStore store,
    ITaskQueueWriter tasks,
    IOptions<StorageUsageOptions> options) : ITransactionlessTaskHandler<StorageUsageOrgPayload>
{
    public string TaskType => StorageUsageSweeps.OrgTaskType;

    public async ValueTask HandleAsync(
        StorageUsageOrgPayload payload,
        Guid orgId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (!options.Value.Enabled)
        {
            return;
        }

        IReadOnlyList<Guid> projects;
        await using (await scopes.BeginAsync(orgId, projectId: null, readOnlyTransaction: true, cancellationToken).ConfigureAwait(false))
        {
            projects = await store.ProjectIdsAsync(orgId, cancellationToken).ConfigureAwait(false);
        }

        foreach (var projectId in projects)
        {
            await tasks.EnqueueAsync(ProjectTask(orgId, projectId, payload.Cycle), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The project task for one cycle. The key carries the org, the project and the cycle, so a second fire, worker or
    /// org retry inserts nothing.
    /// </summary>
    internal static TaskEnqueue ProjectTask(Guid orgId, Guid projectId, string cycle) => new()
    {
        Queue = EvidgateSweeps.MaintenanceQueue,
        TaskType = StorageUsageSweeps.ProjectTaskType,
        OrgId = orgId,
        IdempotencyKey = string.Create(
            CultureInfo.InvariantCulture,
            $"{StorageUsageSweeps.ProjectTaskType}:{orgId:D}:{projectId:D}:{cycle}"),
        PayloadJson = JsonSerializer.Serialize(new { cycle, project_id = projectId }),
    };
}

/// <summary>Runs one project's daily roll-up for the closed days its clock still allows.</summary>
internal sealed class StorageUsageProjectTaskHandler(
    StorageUsageRollup rollup,
    IOptions<StorageUsageOptions> options) : ITransactionlessTaskHandler<StorageUsageProjectPayload>
{
    public string TaskType => StorageUsageSweeps.ProjectTaskType;

    public async ValueTask HandleAsync(
        StorageUsageProjectPayload payload,
        Guid orgId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (options.Value.Enabled)
        {
            await rollup.RunAsync(orgId, payload.ProjectId, cancellationToken).ConfigureAwait(false);
        }
    }
}
