using Evidgate.BuildingBlocks.Persistence.Tenancy;

namespace Evidgate.Modules.Healing.Application;

/// <summary>The incident row the rule labelling locks before it reads anything.</summary>
/// <param name="Id">The incident id.</param>
/// <param name="ErrorClass">The captured failure class the rule table reads.</param>
/// <param name="LocatorAction">The validated locator action, or null.</param>
/// <param name="ContentHash">The stored content hash, or null while no context exists.</param>
/// <param name="State">The stored incident state.</param>
/// <param name="AttemptId">The failing attempt, an evidence pointer.</param>
/// <param name="TraceArtifactId">The linked trace, or null.</param>
/// <param name="DomArtifactId">The linked DOM snapshot, or null.</param>
/// <param name="A11yArtifactId">The linked accessibility snapshot, or null.</param>
internal sealed record IncidentLabelTarget(
    Guid Id,
    string? ErrorClass,
    string? LocatorAction,
    string? ContentHash,
    string State,
    Guid AttemptId,
    Guid? TraceArtifactId,
    Guid? DomArtifactId,
    Guid? A11yArtifactId);

/// <summary>One append-only label row to insert; null members are cast by the store so a null binds.</summary>
/// <param name="Label">One of the closed triage labels.</param>
/// <param name="LabelSource">Who gave the label (<c>rule</c>, <c>model</c> or <c>human</c>).</param>
/// <param name="RuleId">The rule table row id, non-null only for a rule label.</param>
/// <param name="RuleVersion">The rule table version, non-null only for a rule label.</param>
/// <param name="EvidenceRefsJson">The typed evidence pointers, already serialised JSON.</param>
/// <param name="Reason">A human or model reason, or null.</param>
/// <param name="CreatedBy">The person who labelled it, non-null only for a human label.</param>
internal sealed record IncidentLabelWrite(
    string Label,
    string LabelSource,
    string? RuleId,
    string? RuleVersion,
    string EvidenceRefsJson,
    string? Reason,
    Guid? CreatedBy);

/// <summary>
/// The persistence seam of the triage label over the incident row and the append-only label history, Dapper on the
/// worker's tenant transaction. A rule never replaces a label: the store only reads the current one and inserts.
/// </summary>
internal interface IIncidentLabelStore
{
    /// <summary>
    /// Locks the incident row of the tenant's scope (must match its project and run), or null when absent. Takes
    /// <c>for no key update</c>, not <c>for update</c>: a concurrent label insert holds only the key-share lock of
    /// the foreign key, so the lock never deadlocks with it and the unique index below answers the race.
    /// </summary>
    Task<IncidentLabelTarget?> LockAsync(
        Guid projectId, Guid runId, Guid incidentId, CancellationToken cancellationToken);

    /// <summary>The source of the incident's current label (<c>superseded_by is null</c>), or null when it has none.</summary>
    Task<string?> CurrentSourceAsync(Guid incidentId, CancellationToken cancellationToken);

    /// <summary>
    /// Inserts a current label row, doing nothing when the incident already has one; answers the rows inserted
    /// (0 or 1), so a loser of the race writes nothing and never errors. An inserted row also writes the
    /// <c>incident.labeled</c> outbox event in the same transaction, whoever gave the label.
    /// </summary>
    Task<int> InsertAsync(
        Guid projectId, Guid incidentId, IncidentLabelWrite write, CancellationToken cancellationToken);

    /// <summary>Moves an open incident to <c>triaged</c>; answers the rows written (0 or 1).</summary>
    Task<int> MarkTriagedAsync(Guid incidentId, CancellationToken cancellationToken);
}
