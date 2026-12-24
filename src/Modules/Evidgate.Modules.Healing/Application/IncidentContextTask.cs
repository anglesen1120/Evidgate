using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Healing.Application;

/// <summary>Payload of the <c>incident.created</c> task: ids only, never error text or locator data.</summary>
/// <param name="OrgId"><c>org_id</c>: the tenant, which must agree with the row's scope.</param>
/// <param name="ProjectId"><c>project_id</c>: the incident's project.</param>
/// <param name="RunId"><c>run_id</c>: the incident's run.</param>
/// <param name="IncidentId"><c>incident_id</c>: the new incident to capture context for.</param>
internal sealed record IncidentCreatedPayload(Guid OrgId, Guid ProjectId, Guid RunId, Guid IncidentId);

/// <summary>
/// The <c>incident.created</c> consumer: runs the capture inside the worker's tenant transaction. It places no network
/// call, so the scope-owning consumer commits and a failure retries and dead-letters under the queue's own rules.
/// </summary>
internal sealed partial class IncidentCreatedTaskHandler(
    IServiceScopeFactory serviceScopes,
    ILogger<IncidentCreatedTaskHandler> logger) : ITaskHandler<IncidentCreatedPayload>
{
    /// <inheritdoc />
    public string TaskType => IncidentCreated.Action;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        IncidentCreatedPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (scope is null || payload.OrgId != scope.OrgId)
        {
            // The scope's org is the only identity the work may run under; a payload naming another is a misrouted row.
            throw new InvalidOperationException(
                "the incident.created task has no tenant scope or names another org, so no context is captured");
        }

        if (payload.ProjectId == Guid.Empty || payload.RunId == Guid.Empty || payload.IncidentId == Guid.Empty)
        {
            throw new InvalidOperationException("the incident.created task names no project, run or incident");
        }

        await using var services = serviceScopes.CreateAsyncScope();
        var capture = services.ServiceProvider.GetRequiredService<CaptureIncidentContextHandler>();
        var result = await capture
            .Handle(new CaptureIncidentContext(payload.ProjectId, payload.RunId, payload.IncidentId), cancellationToken)
            .ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            // Never swallow: a returned failure would let the consumer mark the row done with nothing written.
            throw new InvalidOperationException(
                $"capturing context for incident {payload.IncidentId:D} was refused "
                + $"({result.Error?.Code ?? "unknown"}), so the task is retried");
        }

        LogCaptured(logger, payload.IncidentId, result.Value);
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "incident {IncidentId} context capture wrote {Count} row(s)")]
    private static partial void LogCaptured(ILogger logger, Guid incidentId, int count);
}
