namespace Evidgate.Modules.Catalog.Contracts;

/// <summary>
/// The bounds of an imported test identity, shared by the report path that observes it and the catalog that stores it.
/// The name and the suite come from an untrusted report.
/// </summary>
public static class CaseImportLimits
{
    /// <summary>The most characters of a suite (<c>classname</c>) a stored identity carries.</summary>
    public const int MaxSuiteKeyLength = 512;

    /// <summary>The most characters of a test name a stored identity carries.</summary>
    public const int MaxNameLength = 512;

    /// <summary>The most distinct new identities one report records.</summary>
    public const int MaxNewPerReport = 1000;

    /// <summary>The most distinct identities one report hands over, known ones included.</summary>
    public const int MaxObservedPerReport = 10_000;

    /// <summary>The most identities of one project that may wait for a decision; concurrent reports may overshoot by their own batch.</summary>
    public const int MaxPendingPerProject = 10_000;

    /// <summary>
    /// True when the pair can be stored and shown: a name that is not blank, both parts within their bounds, no control
    /// character and no unpaired surrogate. An empty suite is allowed.
    /// </summary>
    public static bool IsStorable(string suiteKey, string name)
    {
        ArgumentNullException.ThrowIfNull(suiteKey);
        ArgumentNullException.ThrowIfNull(name);

        return suiteKey.Length <= MaxSuiteKeyLength
            && name.Length <= MaxNameLength
            && !string.IsNullOrWhiteSpace(name)
            && IsPlainText(suiteKey)
            && IsPlainText(name);
    }

    private static bool IsPlainText(ReadOnlySpan<char> value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (char.IsControl(character) || char.IsLowSurrogate(character))
            {
                return false;
            }

            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= value.Length || !char.IsLowSurrogate(value[index + 1]))
                {
                    return false;
                }

                index++;
            }
        }

        return true;
    }
}

/// <summary>One testcase a report named that no planned execution matched.</summary>
/// <param name="SuiteKey">The raw <c>classname</c>; empty when the report omits it.</param>
/// <param name="Name">The raw test name.</param>
public sealed record ObservedCaseIdentity(string SuiteKey, string Name);

/// <summary>Records the identities a report could not attribute, inside the caller's tenant transaction.</summary>
public interface ICaseImportRegistry
{
    /// <summary>
    /// Adds one provisional row per identity the project does not know yet, in one statement. A known key, whatever its
    /// state, is left as it is.
    /// </summary>
    /// <param name="projectId">The project of the run that reported them.</param>
    /// <param name="runId">The run that reported them first.</param>
    /// <param name="producerId">The producer kind the run's manifest declares.</param>
    /// <param name="identities">The observed identities; unstorable ones are not recorded.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>How many new identities were not recorded, because of their shape or the project's pending bound.</returns>
    ValueTask<int> RecordObservedAsync(
        Guid projectId,
        Guid runId,
        string producerId,
        IReadOnlyCollection<ObservedCaseIdentity> identities,
        CancellationToken cancellationToken);
}

/// <summary>A case that was just registered and may be what a pending identity stands for.</summary>
/// <param name="CaseId">The case.</param>
/// <param name="CaseName">The case's name.</param>
/// <param name="FilePath">The case's file path.</param>
public sealed record CaseImportCandidate(Guid CaseId, string CaseName, string FilePath);

/// <summary>Proposes mappings for pending identities when cases are registered. It never binds one.</summary>
public interface ICaseImportMatcher
{
    /// <summary>
    /// A pending key that exactly one of the candidates answers to gets it as its proposal; one that two or more answer
    /// to, or that already carries a different proposal, becomes <c>conflicted</c>. Runs in the caller's transaction.
    /// </summary>
    /// <param name="projectId">The project the candidates belong to.</param>
    /// <param name="candidates">The cases registered by this call.</param>
    /// <param name="cancellationToken">Cancels the reads and writes.</param>
    ValueTask ProposeAsync(Guid projectId, IReadOnlyList<CaseImportCandidate> candidates, CancellationToken cancellationToken);
}

/// <summary>One imported identity and what has been decided about it.</summary>
/// <param name="Id">Mapping id.</param>
/// <param name="ProjectId">Owning project.</param>
/// <param name="ProducerId">The producer kind that reports it.</param>
/// <param name="SuiteKey">The suite (<c>classname</c>), possibly empty; untrusted text.</param>
/// <param name="Name">The test name as reported; untrusted text, show it as text only.</param>
/// <param name="State"><c>unmapped</c>, <c>mapped</c> or <c>conflicted</c>.</param>
/// <param name="CaseId">The bound case; null while pending and when dismissed.</param>
/// <param name="ProposedCaseId">A unique-match proposal that binds nothing.</param>
/// <param name="Dismissed">True when the identity was decided to stand for no case.</param>
/// <param name="FirstSeenRunId">The run that first reported it; null for a manual registration.</param>
/// <param name="ResolvedAt">When it was bound or dismissed.</param>
/// <param name="CreatedAt">When the row was created.</param>
public sealed record CaseImportMappingDto(
    Guid Id,
    Guid ProjectId,
    string ProducerId,
    string SuiteKey,
    string Name,
    string State,
    Guid? CaseId,
    Guid? ProposedCaseId,
    bool Dismissed,
    Guid? FirstSeenRunId,
    DateTimeOffset? ResolvedAt,
    DateTimeOffset CreatedAt);

/// <summary>A keyset page of imported identities.</summary>
/// <param name="Items">The mappings, oldest first.</param>
/// <param name="NextCursor">Cursor of the next page, or null.</param>
public sealed record CaseImportMappingListResponse(IReadOnlyList<CaseImportMappingDto> Items, string? NextCursor);

/// <summary>Body of <c>POST /v1/projects/{p}/case-import-mappings</c>: bind an identity before it is reported.</summary>
/// <param name="ProducerId">The producer kind that will report it.</param>
/// <param name="SuiteKey">The suite (<c>classname</c>), possibly empty.</param>
/// <param name="Name">The test name.</param>
/// <param name="CaseId">The case it stands for.</param>
public sealed record CreateCaseImportMappingRequest(string ProducerId, string SuiteKey, string Name, Guid CaseId);

/// <summary>Body of <c>POST /v1/case-import-mappings/{m}/resolve</c>: exactly one of the two members.</summary>
/// <param name="CaseId">The case to bind.</param>
/// <param name="Action"><c>dismiss</c>: the identity stands for no case.</param>
public sealed record ResolveCaseImportMappingRequest(Guid? CaseId, string? Action);
