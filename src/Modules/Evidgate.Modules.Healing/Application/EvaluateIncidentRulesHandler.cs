using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Healing.Domain;

namespace Evidgate.Modules.Healing.Application;

/// <summary>Gives one captured incident its first label from the fixed rule table.</summary>
/// <param name="ProjectId">The project of the run.</param>
/// <param name="RunId">The run the incident belongs to.</param>
/// <param name="IncidentId">The incident to label.</param>
internal sealed record EvaluateIncidentRules(Guid ProjectId, Guid RunId, Guid IncidentId);

/// <summary>
/// The <c>evaluate_incident_rules</c> handler: inside the worker's tenant transaction it locks a captured incident,
/// applies the fixed rule table to its stored error class and locator action, and appends the label (with its outbox
/// event), moves the state to <c>triaged</c> and audits in that transaction. A rule never replaces a label, so an
/// incident that already has a current label is left alone. The evidence pointers are ids and rule names only, never
/// failure text.
/// </summary>
internal sealed class EvaluateIncidentRulesHandler(
    IIncidentLabelStore store,
    IAuditTrail audit,
    ITenantDb db,
    ITenantScopeAccessor scopes)
{
    private const string AuditAction = "incident.labeled";
    private static readonly AuditActor SystemActor = new(AuditActorTypes.System, "system");

    // The evidence CHECK compares the JSON keys by their exact lower-case spelling; camelCase reaches it verbatim.
    private static readonly JsonSerializerOptions EvidenceOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Runs the rule evaluation; the result is the number of label rows written (0 or 1).</summary>
    internal async ValueTask<Result<int>> Handle(EvaluateIncidentRules command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.ProjectId == Guid.Empty || command.RunId == Guid.Empty || command.IncidentId == Guid.Empty)
        {
            return Result.Failure<int>(Error.Invalid("A project, a run and an incident are required."));
        }

        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Healing, nameof(EvaluateIncidentRules));
        var scope = scopes.Require();
        var target = await store.LockAsync(command.ProjectId, command.RunId, command.IncidentId, cancellationToken)
            .ConfigureAwait(false);
        if (target is null || target.ContentHash is null)
        {
            // Absent (another scope, an unknown id) or not yet captured: nothing to label, nothing to audit.
            return Result.Success<int>(0);
        }

        var current = await store.CurrentSourceAsync(target.Id, cancellationToken).ConfigureAwait(false);
        if (current is not null && !IncidentLabelSources.MayReplace(current, IncidentLabelSources.Rule))
        {
            // A rule never replaces anything: a model or human current label stands, and the task writes nothing.
            return Result.Success<int>(0);
        }

        var verdict = IncidentTriageRules.Evaluate(target.ErrorClass, target.LocatorAction);
        var inserted = await store
            .InsertAsync(command.ProjectId, target.Id, RuleWrite(target, verdict), cancellationToken)
            .ConfigureAwait(false);
        if (inserted == 0)
        {
            // Another session inserted the current row between the read and the insert: its label stands.
            return Result.Success<int>(0);
        }

        var moved = await store.MarkTriagedAsync(target.Id, cancellationToken).ConfigureAwait(false);
        await RecordAuditAsync(scope.OrgId, command.ProjectId, target, moved == 1, verdict, cancellationToken)
            .ConfigureAwait(false);

        // Counted after the commit this handler does not own, so a rolled-back attempt or a repeat adds nothing.
        var label = verdict.Label;
        scope.AfterCommit(() => EvidgateTelemetry.RecordIncidentLabeled(label, IncidentLabelSources.Rule));
        return Result.Success<int>(inserted);
    }

    private static IncidentLabelWrite RuleWrite(IncidentLabelTarget target, IncidentTriageVerdict verdict) =>
        new(
            verdict.Label,
            IncidentLabelSources.Rule,
            verdict.RuleId,
            IncidentTriageRules.Version,
            Evidence(target, verdict),
            Reason: null,
            CreatedBy: null);

    // Typed pointers only: ids of the rows the verdict rested on and the versioned rule that gave it.
    private static string Evidence(IncidentLabelTarget target, IncidentTriageVerdict verdict)
    {
        var references = new List<EvidenceRef>(6)
        {
            new("incident_context", target.Id.ToString("D")),
            new("attempt", target.AttemptId.ToString("D")),
        };
        foreach (var artifact in new[] { target.TraceArtifactId, target.DomArtifactId, target.A11yArtifactId })
        {
            if (artifact is { } id)
            {
                references.Add(new("artifact", id.ToString("D")));
            }
        }

        references.Add(new("rule", verdict.Reference));
        return JsonSerializer.Serialize(references, EvidenceOptions);
    }

    private async Task RecordAuditAsync(
        Guid org,
        Guid projectId,
        IncidentLabelTarget target,
        bool stateMoved,
        IncidentTriageVerdict verdict,
        CancellationToken cancellationToken)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["rule_id"] = verdict.Reference,
            ["outcome"] = verdict.Label,
        };
        if (stateMoved)
        {
            metadata["from_state"] = target.State;
            metadata["to_state"] = "triaged";
        }

        var ownsAudit = !audit.HasUnit;
        using var unit = audit.BeginUnit();
        audit.Describe(new AuditObject("incident", target.Id.ToString("D"), Metadata: metadata, ProjectId: projectId));
        audit.Record(AuditAction, SystemActor);
        if (ownsAudit)
        {
            await audit.FlushAsync(org, db, cancellationToken).ConfigureAwait(false);
        }
    }

    // Serialised with the lower-case keys the database's evidence CHECK names.
    private sealed record EvidenceRef(string Type, string Id);
}
