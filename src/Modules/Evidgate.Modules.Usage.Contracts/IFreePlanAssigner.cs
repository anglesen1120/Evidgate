namespace Evidgate.Modules.Usage.Contracts;

/// <summary>Binds a self-made organization to the configured free plan.</summary>
public interface IFreePlanAssigner
{
    /// <summary>
    /// Assigns the newest revision of the free plan on the open tenant transaction of
    /// <paramref name="organizationId"/>, whose sign-up is already admitted. Returns the revision, or null when no
    /// plan has the configured code. The audit row and the commit are the caller's.
    /// </summary>
    Task<Guid?> AssignAsync(Guid organizationId, CancellationToken cancellationToken);
}
