namespace Evidgate.Modules.Healing.Application;

/// <summary>What generation reads of an incident and its current label.</summary>
/// <param name="LocatorStrategy">The failed locator's strategy, or null when none was captured.</param>
/// <param name="OldLocator">The masked locator value; the role for a role locator.</param>
/// <param name="OldLocatorName">The masked accessible name of a role locator, else null.</param>
/// <param name="ContentHash">The captured context's hash, or null while there is none.</param>
/// <param name="ContextCapturedAt">When the context was stored; null for a context stored before this was kept.</param>
/// <param name="Label">The current label, or null.</param>
/// <param name="LabelCreatedAt">When the current label was given, or null.</param>
internal sealed record CandidateIncident(
    Guid RunId,
    Guid CaseId,
    string? LocatorStrategy,
    string? OldLocator,
    string? OldLocatorName,
    string? LocatorAction,
    string? ContentHash,
    DateTimeOffset? ContextCapturedAt,
    string? Label,
    DateTimeOffset? LabelCreatedAt);

/// <summary>One stored candidate of an incident: its hash and whether it counts against the cap.</summary>
internal sealed record CandidateLedgerRow(string CandidateHash, bool Live);

/// <summary>One candidate to insert, in <c>proposed</c>.</summary>
internal sealed record CandidateWrite(
    Guid Id,
    Guid ProjectId,
    Guid IncidentId,
    string Strategy,
    string CandidateHash,
    Guid BaseScriptRevision,
    string BaseContentHash,
    string ContextHash,
    string RuleVersion,
    int StepNo,
    string OldLocatorJson,
    string NewLocatorJson,
    Guid PatchArtifactId,
    string Uniqueness,
    decimal Confidence,
    string RetrievalRefsJson,
    DateTimeOffset ExpiresAt);

/// <summary>Generation's reads of an incident and its writes of candidates, on the caller's tenant transaction.</summary>
internal interface ICandidateWriteStore
{
    /// <summary>The incident with its current label, or null when the project has no such incident.</summary>
    Task<CandidateIncident?> ReadIncidentAsync(Guid projectId, Guid incidentId, CancellationToken cancellationToken);

    /// <summary>
    /// Locks the incident row until the transaction ends; false when it is absent. Generations of one incident wait
    /// for each other here, so the live count and the hashes read after it cannot change before the insert.
    /// </summary>
    Task<bool> LockIncidentAsync(Guid projectId, Guid incidentId, CancellationToken cancellationToken);

    /// <summary>Every candidate the incident has, of any state.</summary>
    Task<IReadOnlyList<CandidateLedgerRow>> LedgerAsync(Guid incidentId, CancellationToken cancellationToken);

    /// <summary>Inserts one candidate.</summary>
    Task InsertAsync(CandidateWrite write, CancellationToken cancellationToken);
}
