namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>One frozen evidence revision of a run, as far as a written summary of the run's results needs it.</summary>
/// <param name="RunId">The run.</param>
/// <param name="RevisionNo">The revision number.</param>
/// <param name="Completeness"><c>complete</c> or <c>incomplete</c>.</param>
/// <param name="Missing">The revision's own reason codes, verbatim; empty exactly when it is complete.</param>
public sealed record RunRevisionFacts(Guid RunId, int RevisionNo, string Completeness, IReadOnlyList<string> Missing);

/// <summary>The answer of a run and revision lookup: whether the run is visible, and the revision asked for.</summary>
/// <param name="RunFound">False when the id names no run of the project: unknown, another tenant's and a sibling project's are one answer.</param>
/// <param name="Revision">The asked revision, else the newest; null when the run holds none (or not the asked number).</param>
public sealed record RunRevisionLookup(bool RunFound, RunRevisionFacts? Revision);

/// <summary>What the frozen evidence of one planned execution says about how it went wrong.</summary>
/// <param name="ExecutionKey">The planned execution.</param>
/// <param name="Attempts">How many attempts the revision admits for it.</param>
/// <param name="ErrorSummary">The producer's error summary of the latest admitted attempt that has one, or null. Untrusted text.</param>
public sealed record ExecutionAttemptFacts(string ExecutionKey, int Attempts, string? ErrorSummary)
{
    /// <summary>The type name only: the error summary is untrusted and must not reach a log.</summary>
    public override string ToString() => nameof(ExecutionAttemptFacts);
}

/// <summary>
/// Reads the stored facts a written summary of a run's results rests on, without the caller reading the run or event
/// tables. Every read is bound to one project of the caller's organization, runs inside the caller's tenant
/// transaction and writes nothing.
/// </summary>
public interface IRunResultFactsReader
{
    /// <summary>The run's evidence revision <paramref name="revisionNo"/>, or its newest when that is null.</summary>
    /// <param name="projectId">The project the run must belong to.</param>
    /// <param name="runId">The run.</param>
    /// <param name="revisionNo">The revision asked for, or null for the newest.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    ValueTask<RunRevisionLookup> FindRevisionAsync(
        Guid projectId, Guid runId, int? revisionNo, CancellationToken cancellationToken);

    /// <summary>The revisions asked for, in one statement; a run or revision the project does not hold has no row.</summary>
    /// <param name="projectId">The project the runs must belong to.</param>
    /// <param name="revisions">The runs and the revisions to read.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    ValueTask<IReadOnlyList<RunRevisionFacts>> ReadRevisionsAsync(
        Guid projectId, IReadOnlyList<ReleaseRunRevision> revisions, CancellationToken cancellationToken);

    /// <summary>
    /// The attempt count and the latest error summary of each named execution at one revision: the attempts
    /// <see cref="FrozenAttemptMembership"/> admits, and the non-stale <c>test.finished</c> reports received by the
    /// time the revision was frozen. An execution with no row is absent from the answer.
    /// </summary>
    /// <param name="projectId">The project the run must belong to.</param>
    /// <param name="runId">The run.</param>
    /// <param name="revisionNo">The revision.</param>
    /// <param name="executionKeys">At most one page of executions the caller already bounded.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    ValueTask<IReadOnlyList<ExecutionAttemptFacts>> ReadAttemptFactsAsync(
        Guid projectId,
        Guid runId,
        int revisionNo,
        IReadOnlyList<string> executionKeys,
        CancellationToken cancellationToken);
}
