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
/// <param name="Snapshot">The masking of the outline read before this transaction; null when none was read.</param>
internal sealed record CaptureIncidentContext(
    Guid ProjectId, Guid RunId, Guid IncidentId, IncidentSnapshotMasking? Snapshot = null);

/// <summary>What masking one outline artifact found, for the incident's redaction report.</summary>
internal sealed record IncidentSnapshotMasking(Guid ArtifactId, IReadOnlyList<RedactionFinding> Findings);

/// <summary>The outline artifact the capture would link, with what is needed to read it outside a transaction.</summary>
internal sealed record IncidentSnapshotCandidate(Guid ArtifactId, SnapshotArtifact Artifact);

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
    ISnapshotArtifactReader snapshots,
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
        var input = await ReadInputAsync(command, cancellationToken).ConfigureAwait(false);
        if (input is not var (target, facts, rows))
        {
            // Absent (another scope, an unknown id) or already captured: nothing to write, nothing to audit.
            return Result.Success<int>(0);
        }

        var write = IncidentContextBuilder.Build(target, facts, rows, redaction, fingerprints, command.Snapshot);
        var written = await store.WriteAsync(target.Id, write, cancellationToken).ConfigureAwait(false);
        if (written == 1)
        {
            await RecordAuditAsync(org, target.Id, cancellationToken).ConfigureAwait(false);
            await EnqueueRulesAsync(scope, command, cancellationToken).ConfigureAwait(false);
        }

        return Result.Success<int>(written);
    }

    /// <summary>
    /// The outline artifact the capture would link now, or null when there is nothing to capture or to read. The
    /// caller drops this transaction, so the bytes are fetched with none open.
    /// </summary>
    internal async ValueTask<IncidentSnapshotCandidate?> FindSnapshotAsync(
        CaptureIncidentContext command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var input = await ReadInputAsync(command, cancellationToken).ConfigureAwait(false);
        if (input is not var (target, facts, rows)
            || IncidentContextBuilder.SelectFiles(rows, target.AttemptId, facts.AttemptNo).A11y is not { } selected)
        {
            return null;
        }

        var artifact = await snapshots
            .FindAsync(scopes.Require().OrgId, command.ProjectId, selected.Id, cancellationToken)
            .ConfigureAwait(false);
        return artifact is null ? null : new IncidentSnapshotCandidate(selected.Id, artifact);
    }

    /// <summary>Locks the incident and reads what its context is built from; null when there is nothing to do.</summary>
    private async ValueTask<(IncidentContextTarget Target, IncidentAttemptFacts Facts, IReadOnlyList<AttemptArtifact> Rows)?>
        ReadInputAsync(CaptureIncidentContext command, CancellationToken cancellationToken)
    {
        var target = await store.LockAsync(command.ProjectId, command.RunId, command.IncidentId, cancellationToken)
            .ConfigureAwait(false);
        if (target is null || target.ContentHash is not null)
        {
            return null;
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
        return (target, facts, rows);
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
