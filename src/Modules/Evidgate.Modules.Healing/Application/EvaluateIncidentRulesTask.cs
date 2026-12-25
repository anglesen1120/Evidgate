using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// The <c>evaluate_incident_rules</c> consumer: runs the rule evaluation inside the worker's tenant transaction. It
/// places no network call and holds no model, so the scope-owning consumer commits and a failure retries and
/// dead-letters under the queue's own rules.
/// </summary>
internal sealed partial class EvaluateIncidentRulesTaskHandler(
    IServiceScopeFactory serviceScopes,
    ILogger<EvaluateIncidentRulesTaskHandler> logger) : ITaskHandler<EvaluateIncidentRulesPayload>
{
    /// <inheritdoc />
    public string TaskType => IncidentTasks.EvaluateIncidentRules;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        EvaluateIncidentRulesPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (scope is null || payload.OrgId != scope.OrgId)
        {
            // The scope's org is the only identity the work may run under; a payload naming another is a misrouted row.
            throw new InvalidOperationException(
                "the evaluate_incident_rules task has no tenant scope or names another org, so no label is given");
        }

        if (payload.ProjectId == Guid.Empty || payload.RunId == Guid.Empty || payload.IncidentId == Guid.Empty)
        {
            throw new InvalidOperationException("the evaluate_incident_rules task names no project, run or incident");
        }

        await using var services = serviceScopes.CreateAsyncScope();
        var evaluate = services.ServiceProvider.GetRequiredService<EvaluateIncidentRulesHandler>();
        var result = await evaluate
            .Handle(new EvaluateIncidentRules(payload.ProjectId, payload.RunId, payload.IncidentId), cancellationToken)
            .ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            // Never swallow: a returned failure would let the consumer mark the row done with nothing labelled.
            throw new InvalidOperationException(
                $"evaluating rules for incident {payload.IncidentId:D} was refused "
                + $"({result.Error?.Code ?? "unknown"}), so the task is retried");
        }

        LogEvaluated(logger, payload.IncidentId, result.Value);
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "incident {IncidentId} rule evaluation wrote {Count} label row(s)")]
    private static partial void LogEvaluated(ILogger logger, Guid incidentId, int count);
}
