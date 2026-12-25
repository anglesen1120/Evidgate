using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.BuildingBlocks.Observability;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Healing.Application;

/// <summary>Captures the masked context, failed locator and evidence links of one incident.</summary>
/// <param name="ProjectId">The project of the run.</param>
/// <param name="RunId">The run the incident belongs to.</param>
/// <param name="IncidentId">The incident to capture.</param>
internal sealed record CaptureIncidentContext(Guid ProjectId, Guid RunId, Guid IncidentId);

/// <summary>
/// The <c>incident.created</c> continuation: inside the worker's tenant transaction it locks the incident, reads the
/// attempt's facts and the execution's context artifacts through the two module contracts, masks and caps the text,
/// and writes all context columns in one update with its content hash. A row already carrying a hash is left alone.
/// The write that stored the context also enqueues the incident's rule task in the same transaction, so a labelled
/// incident always has its context and a rolled-back capture leaves no task behind.
/// </summary>
internal sealed class CaptureIncidentContextHandler(
    IIncidentAttemptFacts attemptFacts,
    IAttemptArtifactReader artifacts,
    IRedactionPipeline redaction,
    IIncidentContextStore store,
    IAuditTrail audit,
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IncidentFingerprintRegistry fingerprints,
    ITaskQueueWriter tasks,
    IOptions<TasksOptions> taskOptions)
{
    private const string AuditAction = "incident.context_captured";
    private static readonly AuditActor SystemActor = new(AuditActorTypes.System, "system");

    /// <summary>Runs the capture; the result is the number of incident rows written (0 or 1).</summary>
    internal async ValueTask<Result<int>> Handle(CaptureIncidentContext command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.ProjectId == Guid.Empty || command.RunId == Guid.Empty || command.IncidentId == Guid.Empty)
        {
            return Result.Failure<int>(Error.Invalid("A project, a run and an incident are required."));
        }

        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Healing, nameof(CaptureIncidentContext));
        var scope = scopes.Require();
        var org = scope.OrgId;
        var target = await store.LockAsync(command.ProjectId, command.RunId, command.IncidentId, cancellationToken)
            .ConfigureAwait(false);
        if (target is null || target.ContentHash is not null)
        {
            // Absent (another scope, an unknown id) or already captured: nothing to write, nothing to audit.
            return Result.Success<int>(0);
        }

        var facts = await attemptFacts.FindAsync(command.ProjectId, command.RunId, target.AttemptId, cancellationToken)
            .ConfigureAwait(false);
        if (facts is null)
        {
            throw new InvalidOperationException("the incident's failing attempt has no failure facts in its project");
        }

        var rows = await artifacts
            .ListAsync(command.ProjectId, command.RunId, target.ExecutionKey, facts.AttemptNo, cancellationToken)
            .ConfigureAwait(false);
        var write = IncidentContextBuilder.Build(target, facts, rows, redaction, fingerprints);
        var written = await store.WriteAsync(target.Id, write, cancellationToken).ConfigureAwait(false);
        if (written == 1)
        {
            await RecordAuditAsync(org, target.Id, cancellationToken).ConfigureAwait(false);
            await EnqueueRulesAsync(scope, command, cancellationToken).ConfigureAwait(false);
        }

        return Result.Success<int>(written);
    }

    private Task<Guid?> EnqueueRulesAsync(ITenantScope scope, CaptureIncidentContext command, CancellationToken cancellationToken) =>
        tasks.EnqueueAsync(
            scope.Connection,
            scope.Transaction,
            new TaskEnqueue
            {
                Queue = TaskQueueRouting.QueueFor(taskOptions.Value, IncidentTasks.EvaluateIncidentRules),
                TaskType = IncidentTasks.EvaluateIncidentRules,
                PayloadJson = IncidentTasks.ToJson(
                    new EvaluateIncidentRulesPayload(scope.OrgId, command.ProjectId, command.RunId, command.IncidentId)),
                IdempotencyKey = IncidentTasks.RulesKey(scope.OrgId, command.IncidentId),
                OrgId = scope.OrgId,
            },
            cancellationToken);

    private async Task RecordAuditAsync(Guid org, Guid incidentId, CancellationToken cancellationToken)
    {
        var ownsAudit = !audit.HasUnit;
        using var unit = audit.BeginUnit();
        audit.Describe(new AuditObject("incident", incidentId.ToString("D")));
        audit.Record(AuditAction, SystemActor);
        if (ownsAudit)
        {
            await audit.FlushAsync(org, db, cancellationToken).ConfigureAwait(false);
        }
    }
}
