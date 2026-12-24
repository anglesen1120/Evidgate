using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>Stores a run's job document. Runs inside the caller's tenant transaction.</summary>
public interface IJobSpecWriter
{
    /// <summary>
    /// Validates, canonicalises and hashes <paramref name="spec"/> and stores it once: the same content for the same
    /// run answers the same hash and adds no row. A refusal (<c>job_spec_invalid</c>) names schema paths and closed
    /// reasons, never a value; an unknown or other-tenant run is <c>not_found</c>.
    /// </summary>
    /// <param name="runId">The run the job belongs to.</param>
    /// <param name="spec">The document.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The document's <c>sha256:</c> hash.</returns>
    ValueTask<Result<string>> WriteAsync(Guid runId, JobSpec spec, CancellationToken cancellationToken);
}

/// <summary>Reads a stored job document. Runs inside the caller's tenant transaction.</summary>
public interface IJobSpecReader
{
    /// <summary>
    /// The document stored under <paramref name="jobSpecHash"/> in the current organization. It fails closed
    /// (<c>job_spec_corrupt</c>) when what was read no longer hashes to that value or does not belong to its row's run.
    /// </summary>
    /// <param name="jobSpecHash">The <c>sha256:</c> hash.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The document, or <c>not_found</c>.</returns>
    ValueTask<Result<StoredJobSpec>> ReadAsync(string jobSpecHash, CancellationToken cancellationToken);
}

/// <summary>A job document as stored.</summary>
/// <param name="JobSpecHash">The hash it is stored under, verified against its content.</param>
/// <param name="RunId">The run it was written for.</param>
/// <param name="Spec">The document.</param>
public sealed record StoredJobSpec(string JobSpecHash, Guid RunId, JobSpec Spec);
