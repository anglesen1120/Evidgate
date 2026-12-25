using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Healing.Domain;
using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Healing.Application;

/// <summary>Settles the pending incidents of one run, at most <paramref name="Limit"/> of them.</summary>
internal sealed record SettleRunIncidents(Guid ProjectId, Guid RunId, int Limit);

/// <summary>
/// Inside the caller's tenant transaction: once the run's late window is closed it binds the files that became ready
/// after the capture, through the same freeze the reconciler uses (no evidence revision is written), links them and
/// closes each pending incident as complete or partial. The captured values are never touched.
/// </summary>
internal sealed class SettleRunIncidentsHandler(
    IRunEventScope runs,
    IEvidenceFreeze freeze,
    IIncidentAttemptFacts attemptFacts,
    IAttemptArtifactReader artifacts,
    IIncidentSettleStore store,
    IAuditTrail audit,
    ITenantDb db,
    ITenantScopeAccessor scopes)
{
    private const string AuditAction = "incident.context_settled";
    private static readonly AuditActor SystemActor = new(AuditActorTypes.System, "system");

    /// <summary>Runs the settle; the result is the number of incidents settled.</summary>
    internal async ValueTask<int> Handle(SettleRunIncidents command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Healing, nameof(SettleRunIncidents));

        // The run row is read FOR SHARE, so no reconcile can freeze this run while the transaction is open.
        var run = await runs.ReadAsync(command.RunId, [], cancellationToken).ConfigureAwait(false);
        if (run is null || !IsClosedForEvidence(run))
        {
            return 0;
        }

        var rows = await store
            .LockPendingAsync(command.ProjectId, command.RunId, command.Limit, cancellationToken)
            .ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return 0;
        }

        // A file that turned ready after the last freeze has no attempt yet, and only a bound file may be linked.
        if (rows.Any(row => row.ContentHash is not null && row.Files.LacksAny))
        {
            await freeze.FreezeAsync(new FreezeRequest(command.RunId, []), cancellationToken).ConfigureAwait(false);
        }

        var org = scopes.Require().OrgId;
        var settled = 0;
        foreach (var row in rows)
        {
            var settlement = await DecideAsync(command, row, cancellationToken).ConfigureAwait(false);
            var written = await store.SettleAsync(row.Id, settlement, cancellationToken).ConfigureAwait(false);
            if (written == 1)
            {
                settled++;
                await RecordAuditAsync(org, row.Id, cancellationToken).ConfigureAwait(false);
            }
        }

        return settled;
    }

    // A live run has no window yet; a canceled one never has one, so it is closed at once.
    private static bool IsClosedForEvidence(RunEventScope run) =>
        !run.LateWindowOpen && run.RunState is "complete" or "incomplete" or "canceled";

    private async Task<IncidentContextSettlement?> DecideAsync(
        SettleRunIncidents command, IncidentContextRow row, CancellationToken cancellationToken)
    {
        if (row.ContentHash is null)
        {
            return null;
        }

        var missing = JsonSerializer.Deserialize<List<string>>(row.ContextMissing!)!;
        IncidentFileSelection? current = null;
        if (row.Files.LacksAny)
        {
            var facts = await attemptFacts
                .FindAsync(command.ProjectId, command.RunId, row.AttemptId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException(
                    "the incident's failing attempt has no failure facts in its project");
            var found = await artifacts
                .ListAsync(command.ProjectId, command.RunId, row.ExecutionKey, facts.AttemptNo, cancellationToken)
                .ConfigureAwait(false);
            current = IncidentContextBuilder.SelectFiles(found, row.AttemptId, facts.AttemptNo);
        }

        return IncidentContextSettler.Settle(row.Files, missing, current);
    }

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
