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
}
