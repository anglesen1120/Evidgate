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

        var settlements = await DecideAsync(command, rows, cancellationToken).ConfigureAwait(false);
        var settled = await store.SettleAsync(settlements, cancellationToken).ConfigureAwait(false);
        await RecordAuditAsync(command.ProjectId, settled, cancellationToken).ConfigureAwait(false);
        return settled.Count;
    }

    // A live run has no window yet; a canceled one never has one, so it is closed at once.
    private static bool IsClosedForEvidence(RunEventScope run) =>
        !run.LateWindowOpen && run.RunState is "complete" or "incomplete" or "canceled";

    /// <summary>One settlement per row; the files of all rows that lack one are read in one statement each.</summary>
    private async Task<List<IncidentSettlementWrite>> DecideAsync(
        SettleRunIncidents command, IReadOnlyList<IncidentContextRow> rows, CancellationToken cancellationToken)
    {
        var lacking = rows.Where(row => row.ContentHash is not null && row.Files.LacksAny).ToList();
        var current = new Dictionary<Guid, IncidentFileSelection>(lacking.Count);
        if (lacking.Count > 0)
        {
            var numbers = await attemptFacts
                .FindAttemptNumbersAsync(
                    command.ProjectId, command.RunId, [.. lacking.Select(row => row.AttemptId)], cancellationToken)
                .ConfigureAwait(false);
            var wanted = lacking
                .Select(row => numbers.TryGetValue(row.AttemptId, out var number)
                    ? (Row: row, Key: new ExecutionAttempt(row.ExecutionKey, number))
                    : throw new InvalidOperationException("an incident's failing attempt is not in its project"))
                .ToList();
            var found = await artifacts
                .ListManyAsync(command.ProjectId, command.RunId, [.. wanted.Select(w => w.Key)], cancellationToken)
                .ConfigureAwait(false);
            foreach (var (row, key) in wanted)
            {
                current[row.Id] = IncidentContextBuilder.SelectFiles(
                    found.GetValueOrDefault(key) ?? [], row.AttemptId, key.AttemptNo);
            }
        }

        return
        [
            .. rows.Select(row => new IncidentSettlementWrite(row.Id, row.ContentHash is null
                ? null
                : IncidentContextSettler.Settle(
                    row.Files,
                    JsonSerializer.Deserialize<List<string>>(row.ContextMissing!)!,
                    current.GetValueOrDefault(row.Id)))),
        ];
    }

    // One unit and one flush for the batch: the organisation's audit lock is held only for the final inserts.
    private async Task RecordAuditAsync(
        Guid projectId, IReadOnlyList<Guid> incidentIds, CancellationToken cancellationToken)
    {
        if (incidentIds.Count == 0)
        {
            return;
        }

        var ownsAudit = !audit.HasUnit;
        using var unit = audit.BeginUnit();
        foreach (var id in incidentIds)
        {
            audit.Describe(new AuditObject("incident", id.ToString("D"), ProjectId: projectId));
            audit.Record(AuditAction, SystemActor);
        }

        if (ownsAudit)
        {
            await audit.FlushAsync(scopes.Require().OrgId, db, cancellationToken).ConfigureAwait(false);
        }
    }
}
