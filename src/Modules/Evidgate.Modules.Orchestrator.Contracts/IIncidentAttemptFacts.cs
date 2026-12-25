namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>
/// What an incident's context capture needs about its failing attempt: the execution identity, the latest report's
/// error summary and failed locator, and the revisions the run was pinned to. Both text values are untrusted.
/// </summary>
/// <param name="ExecutionKey">The immutable execution identity.</param>
/// <param name="AttemptNo">The failing attempt's retry number.</param>
/// <param name="ErrorSummary">The producer's error summary of the latest finished report, or null. Untrusted.</param>
/// <param name="FailedLocatorJson">The failed-locator member of that same report as JSON, or null. Untrusted.</param>
/// <param name="SuiteRevisionId">The suite revision the run was pinned to.</param>
/// <param name="EnvironmentRevisionId">The environment revision the run was pinned to.</param>
public sealed record IncidentAttemptFacts(
    string ExecutionKey,
    int AttemptNo,
    string? ErrorSummary,
    string? FailedLocatorJson,
    Guid SuiteRevisionId,
    Guid EnvironmentRevisionId)
{
    /// <summary>The type name only: the two text members are untrusted and must not reach a log.</summary>
    public override string ToString() => nameof(IncidentAttemptFacts);
}

/// <summary>
/// Reads the facts of one attempt's latest finished report without the caller reading the run or event tables.
/// Every read is bound to one project of the caller's organization and runs inside the caller's tenant transaction.
/// </summary>
public interface IIncidentAttemptFacts
{
    /// <summary>The attempt's facts, or null when this project or tenant has no such attempt of that run.</summary>
    /// <param name="projectId">The project the run must belong to.</param>
    /// <param name="runId">The run of the incident.</param>
    /// <param name="attemptId">The incident's failing attempt.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    ValueTask<IncidentAttemptFacts?> FindAsync(
        Guid projectId, Guid runId, Guid attemptId, CancellationToken cancellationToken);

    /// <summary>The attempt numbers of these attempts, in one read; one this project or tenant has not is absent.</summary>
    /// <param name="projectId">The project the run must belong to.</param>
    /// <param name="runId">The run of the attempts.</param>
    /// <param name="attemptIds">The attempts.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyDictionary<Guid, int>> FindAttemptNumbersAsync(
        Guid projectId, Guid runId, IReadOnlyCollection<Guid> attemptIds, CancellationToken cancellationToken);
}
