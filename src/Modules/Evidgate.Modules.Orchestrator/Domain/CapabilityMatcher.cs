using Evidgate.Modules.Ingestion.Contracts;

namespace Evidgate.Modules.Orchestrator.Domain;

/// <summary>
/// What one job needs from the pool that runs it. Every fact is required, so a fact nobody filled in cannot match
/// by accident.
/// </summary>
/// <param name="EngineFamily">The engine family, compared exactly.</param>
/// <param name="EngineVersion">The exact engine version: <c>1.55</c> is not <c>1.55.0</c>.</param>
/// <param name="Platform">The platform the job runs on.</param>
/// <param name="ProtocolMajor">The adapter protocol major the job speaks.</param>
/// <param name="NeedsCancel">Whether the job must be cancellable while it runs.</param>
internal sealed record JobRequirement(
    string EngineFamily,
    string EngineVersion,
    string Platform,
    int ProtocolMajor,
    bool NeedsCancel);

/// <summary>The first clause a pool does not meet: a closed code that never carries capability text.</summary>
internal enum CapabilityClause
{
    /// <summary>The pool is not active.</summary>
    PoolDisabled,

    /// <summary>The adapter only ingests results, so it executes nothing.</summary>
    IngestOnly,

    /// <summary>Another protocol major.</summary>
    ProtocolMajor,

    /// <summary>Another engine family.</summary>
    EngineFamily,

    /// <summary>Another engine version.</summary>
    EngineVersion,

    /// <summary>The platform is not one the pool offers.</summary>
    Platform,

    /// <summary>The job needs cancel and the adapter does not declare it.</summary>
    Cancel,
}

/// <summary>
/// Whether a pool can run a job: a total function of its arguments that compares ordinally and has no I/O.
/// </summary>
internal static class CapabilityMatcher
{
    /// <summary>
    /// The first unmet clause in the order of <see cref="CapabilityClause"/>, or null when the pool can run the job.
    /// </summary>
    /// <param name="job">What the job needs.</param>
    /// <param name="poolState">The pool's state; anything but <c>active</c> matches nothing.</param>
    /// <param name="pool">The pool's capability.</param>
    internal static CapabilityClause? FirstUnmet(JobRequirement job, string poolState, CapabilityDocument pool)
    {
        if (!string.Equals(poolState, AgentPoolRules.Active, StringComparison.Ordinal))
        {
            return CapabilityClause.PoolDisabled;
        }

        if (pool.Mode != AdapterMode.Full)
        {
            return CapabilityClause.IngestOnly;
        }

        if (pool.Protocol.Major != job.ProtocolMajor)
        {
            return CapabilityClause.ProtocolMajor;
        }

        if (!string.Equals(pool.EngineFamily, job.EngineFamily, StringComparison.Ordinal))
        {
            return CapabilityClause.EngineFamily;
        }

        if (!string.Equals(pool.EngineVersion, job.EngineVersion, StringComparison.Ordinal))
        {
            return CapabilityClause.EngineVersion;
        }

        if (!pool.Platforms.Contains(job.Platform, StringComparer.Ordinal))
        {
            return CapabilityClause.Platform;
        }

        return job.NeedsCancel && !(pool.Supports.TryGetValue("cancel", out var cancel) && cancel)
            ? CapabilityClause.Cancel
            : null;
    }
}
