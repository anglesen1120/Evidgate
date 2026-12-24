namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>A run at the evidence revision a decision read it at.</summary>
/// <param name="RunId">The run.</param>
/// <param name="RevisionNo">The evidence revision number of that run.</param>
public sealed record ReleaseRunRevision(Guid RunId, int RevisionNo);

/// <summary>One planned execution of a run with the outcome its evidence revision admits.</summary>
/// <param name="RunId">The run.</param>
/// <param name="CaseRevisionId">The catalogue case revision the execution runs.</param>
/// <param name="ExecutionKey">The planned execution.</param>
/// <param name="Status">The latest admitted attempt's status, or null when the revision holds no attempt of this execution.</param>
/// <param name="Flaky">True when the latest admitted attempt passed after an earlier one failed.</param>
public sealed record ReleaseRunExecution(Guid RunId, Guid CaseRevisionId, string ExecutionKey, string? Status, bool Flaky);

/// <summary>
/// Reads what the runs of a release executed, inside the caller's tenant transaction. One statement whatever the number
/// of runs or executions; it writes nothing.
/// </summary>
public interface IReleaseRunResultReader
{
    /// <summary>
    /// The executions of each run as its revision admits them, ordered by run and execution key, cut at
    /// <paramref name="limit"/> plus one row so a caller sees that there are more. A run or revision of another project
    /// or organization contributes nothing.
    /// </summary>
    /// <param name="projectId">The project the runs must belong to.</param>
    /// <param name="runs">The runs and the revisions to read them at.</param>
    /// <param name="limit">The most rows the caller accepts.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    ValueTask<IReadOnlyList<ReleaseRunExecution>> ReadAsync(
        Guid projectId,
        IReadOnlyList<ReleaseRunRevision> runs,
        int limit,
        CancellationToken cancellationToken);
}
