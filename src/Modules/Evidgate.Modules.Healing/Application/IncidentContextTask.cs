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
/// The <c>incident.created</c> consumer. It opens its own tenant transactions because the page outline is read from
/// the object store, which no transaction may be open across: the first names the file and is dropped, the file is
/// read and masked, the second captures and commits. A failure retries and dead-letters under the queue's own rules;
/// an outline that cannot be read never is one.
/// </summary>
internal sealed partial class IncidentCreatedTaskHandler(
    ITenantScopeFactory scopes,
    IServiceScopeFactory serviceScopes,
    IncidentSnapshotLoader snapshots,
    ILogger<IncidentCreatedTaskHandler> logger) : ITransactionlessTaskHandler<IncidentCreatedPayload>
{
    /// <inheritdoc />
    public string TaskType => IncidentCreated.Action;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        IncidentCreatedPayload payload,
        Guid orgId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.OrgId != orgId)
        {
            // The row's org is the only identity the work may run under; a payload naming another is a misrouted row.
            throw new InvalidOperationException(
                "the incident.created task names another org than its row, so no context is captured");
        }

        if (payload.ProjectId == Guid.Empty || payload.RunId == Guid.Empty || payload.IncidentId == Guid.Empty)
        {
            throw new InvalidOperationException("the incident.created task names no project, run or incident");
        }

        var command = new CaptureIncidentContext(payload.ProjectId, payload.RunId, payload.IncidentId);
        var candidate = await FindSnapshotAsync(orgId, command, cancellationToken).ConfigureAwait(false);
        if (candidate is not null)
        {
            var read = await snapshots.LoadAsync(candidate.Artifact, cancellationToken).ConfigureAwait(false);
            command = command with { Snapshot = new IncidentSnapshotMasking(candidate.ArtifactId, read.Findings) };
        }

        var written = await CaptureAsync(orgId, command, cancellationToken).ConfigureAwait(false);
        LogCaptured(logger, payload.IncidentId, written);
    }

    private async Task<IncidentSnapshotCandidate?> FindSnapshotAsync(
        Guid orgId, CaptureIncidentContext command, CancellationToken cancellationToken)
    {
        // Writable only for the row lock; never committed.
        await using var tenant = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        await using var services = serviceScopes.CreateAsyncScope();
        return await services.ServiceProvider.GetRequiredService<CaptureIncidentContextHandler>()
            .FindSnapshotAsync(command, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<int> CaptureAsync(
        Guid orgId, CaptureIncidentContext command, CancellationToken cancellationToken)
    {
        await using var tenant = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        await using var services = serviceScopes.CreateAsyncScope();
        var result = await services.ServiceProvider.GetRequiredService<CaptureIncidentContextHandler>()
            .Handle(command, cancellationToken)
            .ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            // Never swallow: a returned failure would let the consumer mark the row done with nothing written.
            throw new InvalidOperationException(
                $"capturing context for incident {command.IncidentId:D} was refused "
                + $"({result.Error?.Code ?? "unknown"}), so the task is retried");
        }

        await tenant.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result.Value;
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "incident {IncidentId} context capture wrote {Count} row(s)")]
    private static partial void LogCaptured(ILogger logger, Guid incidentId, int count);
}
