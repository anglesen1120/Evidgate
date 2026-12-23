namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>Whether a release of a project can be bound to.</summary>
public enum ReleaseTarget
{
    /// <summary>Unknown, another organization's or another project's: one answer, so ids cannot be probed.</summary>
    NotFound,

    /// <summary>Its components are not final yet, so nothing binds to it.</summary>
    Draft,

    /// <summary>It accepts a binding.</summary>
    Bindable,
}

/// <summary>
/// Tells another module whether a release can be bound to, without that module reading the release tables. Runs inside
/// the caller's tenant transaction and writes nothing.
/// </summary>
public interface IReleaseTargetReader
{
    /// <summary>The bind eligibility of <paramref name="releaseId"/> within <paramref name="projectId"/>.</summary>
    /// <param name="releaseId">The release the caller names.</param>
    /// <param name="projectId">The project the release must belong to.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    ValueTask<ReleaseTarget> FindAsync(Guid releaseId, Guid projectId, CancellationToken cancellationToken);
}
