namespace Evidgate.Modules.Policy.Contracts;

/// <summary>Reads a release's newest stored decision inside the caller's tenant transaction.</summary>
public interface IReleaseDecisionReader
{
    /// <summary>
    /// The newest stored decision of the release under a policy of the project, or null when none is stored. A pure
    /// read: it computes, enqueues and writes nothing. The caller checks the read permission.
    /// </summary>
    /// <param name="releaseId">The release.</param>
    /// <param name="projectId">The project the deciding policy must belong to.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    ValueTask<ReleaseDecision?> FindLatestAsync(Guid releaseId, Guid projectId, CancellationToken cancellationToken);

    /// <summary>
    /// One stored decision of the release under a policy of the project, by its id, or null when it is not that
    /// release's and project's. For a caller that pinned a decision and reads it again; a pure read.
    /// </summary>
    /// <param name="releaseId">The release.</param>
    /// <param name="projectId">The project the deciding policy must belong to.</param>
    /// <param name="decisionId">The stored decision.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    ValueTask<ReleaseDecision?> FindAsync(Guid releaseId, Guid projectId, Guid decisionId, CancellationToken cancellationToken);

    /// <summary>
    /// The verdict and completeness of the newest stored decision of each named release, in one statement for the whole
    /// batch: the same row <see cref="FindLatestAsync"/> serves, newest by <c>created_at</c> then id. A release with no
    /// stored decision is absent from the answer. A pure read; the caller checks the read permission and passes only
    /// ids it already scoped.
    /// </summary>
    /// <param name="releaseIds">At most 200 release ids, one page of a list read; empty input performs no query.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    ValueTask<IReadOnlyList<ReleaseDecisionSummary>> FindLatestSummariesAsync(
        IReadOnlyList<Guid> releaseIds,
        CancellationToken cancellationToken);
}
