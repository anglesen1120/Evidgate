namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>One frozen result of a manual case, without executor, note or files.</summary>
/// <param name="CaseId">The manual test case.</param>
/// <param name="VersionId">The pinned authoring version the run executed.</param>
/// <param name="Status">The recorded status, verbatim; null when the case was not executed.</param>
public sealed record ManualCaseResult(Guid CaseId, Guid VersionId, string? Status);

/// <summary>One frozen manual evidence revision bound to a release.</summary>
/// <param name="RevisionId">The evidence revision.</param>
/// <param name="ManualRunId">The closed run it froze.</param>
/// <param name="ReleaseComponentsHash">The component set the run was judged against.</param>
/// <param name="ContentHash">The stored content hash.</param>
/// <param name="ClosedAt">When the run was closed.</param>
/// <param name="Readable">False when the revision's canonical version is not one this build knows.</param>
/// <param name="Results">The frozen results; empty when unreadable.</param>
public sealed record ManualEvidenceRevision(
    Guid RevisionId,
    Guid ManualRunId,
    string? ReleaseComponentsHash,
    string ContentHash,
    DateTimeOffset ClosedAt,
    bool Readable,
    IReadOnlyList<ManualCaseResult> Results);

/// <summary>The revisions bound to one release.</summary>
/// <param name="Revisions">Ordered by close time, then revision id.</param>
/// <param name="Exceeded">True when more revisions are bound than the limit; <paramref name="Revisions"/> is then empty.</param>
public sealed record ManualEvidenceRead(IReadOnlyList<ManualEvidenceRevision> Revisions, bool Exceeded);

/// <summary>Which manual cases a policy requires. Both id lists empty and no priority means "no selector".</summary>
/// <param name="FeatureNodeIds">Feature nodes; each takes its whole subtree.</param>
/// <param name="RequirementIds">Requirements; each takes its linked cases.</param>
/// <param name="MinPriority">Lowest priority that stays selected (<c>critical</c> is the highest).</param>
public sealed record ManualCaseSelector(
    IReadOnlyList<Guid> FeatureNodeIds,
    IReadOnlyList<Guid> RequirementIds,
    string? MinPriority);

/// <summary>One required case and the newest version it must have been executed at.</summary>
/// <param name="CaseId">The manual test case.</param>
/// <param name="VersionId">Its newest version; null when it has none, so no result can satisfy it.</param>
public sealed record ManualRequiredCase(Guid CaseId, Guid? VersionId);

/// <summary>The resolved required-case set.</summary>
/// <param name="SelectorResolved">False when a named node or requirement is not a live one of the project.</param>
/// <param name="Exceeded">True when the set is larger than the limit; <paramref name="Cases"/> is then empty.</param>
/// <param name="Cases">Distinct cases, ordered by case id.</param>
public sealed record ManualRequiredCases(
    bool SelectorResolved,
    bool Exceeded,
    IReadOnlyList<ManualRequiredCase> Cases);

/// <summary>
/// The manual-evidence side of a release decision. Every member runs on the ambient tenant transaction, is scoped to
/// the given project, writes nothing and issues a constant number of statements.
/// </summary>
public interface IManualEvidenceReader
{
    /// <summary>The frozen revisions of the project's runs bound to the release.</summary>
    ValueTask<ManualEvidenceRead> ReadBoundAsync(
        Guid projectId,
        Guid releaseId,
        int limit,
        CancellationToken cancellationToken);

    /// <summary>The live, non-retired cases the selector names, each with its newest version.</summary>
    ValueTask<ManualRequiredCases> ResolveRequiredAsync(
        Guid projectId,
        ManualCaseSelector selector,
        int limit,
        CancellationToken cancellationToken);
}
