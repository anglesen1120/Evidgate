namespace Evidgate.Modules.Evidence.Contracts;

/// <summary>One artifact metadata row of an execution, as the incident context capture reads it.</summary>
/// <param name="Id">The artifact id.</param>
/// <param name="Kind"><c>trace</c>, <c>dom_snapshot</c> or <c>a11y_snapshot</c>.</param>
/// <param name="State">The artifact lifecycle state.</param>
/// <param name="AttemptNo">The attempt the artifact was captured for.</param>
/// <param name="AttemptId">The attempt the artifact is bound to, or null while unbound.</param>
/// <param name="Checksum">The content address <c>sha256:&lt;64 hex&gt;</c>.</param>
/// <param name="CreatedAt">When the artifact metadata row was minted.</param>
public sealed record AttemptArtifact(
    Guid Id,
    string Kind,
    string State,
    int AttemptNo,
    Guid? AttemptId,
    string? Checksum,
    DateTimeOffset CreatedAt);

/// <summary>One execution and the attempt number asked about.</summary>
/// <param name="ExecutionKey">The execution's immutable key.</param>
/// <param name="AttemptNo">The attempt whose rows sort first.</param>
public readonly record struct ExecutionAttempt(string ExecutionKey, int AttemptNo);

/// <summary>
/// The one cross-module read the incident context capture makes of the evidence store: the metadata of an execution's
/// context artifacts inside the caller's tenant scope. It reads metadata only, never the stored bytes.
/// </summary>
public interface IAttemptArtifactReader
{
    /// <summary>
    /// The artifacts of kinds <c>trace</c>, <c>dom_snapshot</c> and <c>a11y_snapshot</c> of one execution in one
    /// project, over all attempts, the current attempt first and newest first within each; bounded.
    /// </summary>
    /// <param name="projectId">The project the artifacts must belong to.</param>
    /// <param name="runId">The run of the execution.</param>
    /// <param name="executionKey">The execution's immutable key.</param>
    /// <param name="attemptNo">The incident's failing attempt number (its rows sort first).</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>At most 64 rows; empty when the execution has none or belongs to another org or project.</returns>
    Task<IReadOnlyList<AttemptArtifact>> ListAsync(
        Guid projectId,
        Guid runId,
        string executionKey,
        int attemptNo,
        CancellationToken cancellationToken);

    /// <summary>
    /// <see cref="ListAsync"/> for several executions of one run in one read, with the same order and bound for each;
    /// an execution without context artifacts is absent.
    /// </summary>
    /// <param name="projectId">The project the artifacts must belong to.</param>
    /// <param name="runId">The run of the executions.</param>
    /// <param name="executions">The executions and the attempt whose rows sort first for each.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyDictionary<ExecutionAttempt, IReadOnlyList<AttemptArtifact>>> ListManyAsync(
        Guid projectId,
        Guid runId,
        IReadOnlyCollection<ExecutionAttempt> executions,
        CancellationToken cancellationToken);
}
