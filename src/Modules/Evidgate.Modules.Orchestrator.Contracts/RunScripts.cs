namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>One approved script revision a run says it executes.</summary>
/// <param name="ScriptId">The generated script.</param>
/// <param name="ContentHash">The <c>sha256:</c> content hash of the revision the run executes.</param>
public sealed record ScriptRevisionPin(Guid ScriptId, string ContentHash);

/// <summary>Why one entry of a run create's <c>script_revisions</c> is refused.</summary>
/// <param name="Index">The 0-based position of the refused entry.</param>
/// <param name="Reason">One of <see cref="NotApproved"/> or <see cref="HashMismatch"/>.</param>
public sealed record ScriptPinFault(int Index, string Reason)
{
    /// <summary>The project has no approved revision of that script, whether or not the id exists elsewhere.</summary>
    public const string NotApproved = "script_revision_not_approved";

    /// <summary>The approved revision of that script has another content hash.</summary>
    public const string HashMismatch = "script_revision_hash_mismatch";
}

/// <summary>One approved script revision, as a create that names it by its own id needs it.</summary>
/// <param name="ScriptId">The generated script the revision was approved from.</param>
/// <param name="ContentHash">The <c>sha256:</c> content hash of the revision.</param>
/// <param name="TestCaseId">The catalogue case the revision was approved for, or null when it has none.</param>
/// <param name="Retired">The script was retired; its revisions start no new hosted run.</param>
public sealed record PinnedScriptRevision(Guid ScriptId, string ContentHash, Guid? TestCaseId, bool Retired);

/// <summary>
/// The script revisions a run executes, owned by the module that owns the scripts. Every call runs inside the caller's
/// tenant transaction, so a refused or failed run create leaves no pin.
/// </summary>
public interface IRunScriptPins
{
    /// <summary>
    /// The approved revision of this project with that id, or null. The script row is share-locked until the
    /// transaction ends, so a concurrent retirement cannot slip between this read and the run it starts.
    /// </summary>
    Task<PinnedScriptRevision?> LockRevisionAsync(Guid projectId, Guid revisionId, CancellationToken cancellationToken);

    /// <summary>The first entry that names no approved revision of this project with exactly that hash, or null.</summary>
    Task<ScriptPinFault?> FindFaultAsync(Guid projectId, IReadOnlyList<ScriptRevisionPin> pins, CancellationToken cancellationToken);

    /// <summary>Stores the pins of a new run; call after the run row is written and after <see cref="FindFaultAsync"/>.</summary>
    Task PinAsync(Guid projectId, Guid runId, IReadOnlyList<ScriptRevisionPin> pins, CancellationToken cancellationToken);

    /// <summary>Marks a run's pins for another look, in the transaction that appends one of its evidence revisions.</summary>
    Task RequeueAsync(Guid projectId, Guid runId, CancellationToken cancellationToken);

    /// <summary>Copies the pins of the parent run onto a rerun, whatever was approved since.</summary>
    Task CopyAsync(Guid projectId, Guid parentRunId, Guid runId, CancellationToken cancellationToken);
}

/// <summary>
/// What one run showed about one catalogue case, as far as script stability needs it. The verdict counts are taken from
/// the attempts admitted to the run's newest evidence revision.
/// </summary>
/// <param name="RunId">The run.</param>
/// <param name="Canceled">The run was canceled and will never have final evidence.</param>
/// <param name="RevisionId">The newest evidence revision, or null while the run is not finished.</param>
/// <param name="RevisionNo">The number of that revision; 0 without one.</param>
/// <param name="FinishedAt">When the run got its first evidence revision; null while the run is not finished.</param>
/// <param name="Origin">
/// <c>hosted</c> for a run Evidgate executed; otherwise the caller-declared <c>ci</c>, <c>local</c> or <c>unknown</c>.
/// </param>
/// <param name="TestCommit">The commit the run declared it tests, or null.</param>
/// <param name="EnvironmentRevisionId">The environment revision of the run, or null.</param>
/// <param name="ComponentsJson">The run's component map as stored; <c>{}</c> when the caller sent none.</param>
/// <param name="CaseRevisionId">A case revision the run planned for the case, or null when it planned none.</param>
/// <param name="CaseRevisions">Distinct case revisions the run planned for the case.</param>
/// <param name="Required">Required planned executions of the case.</param>
/// <param name="PassedFirst">Required executions whose latest attempt passed and is attempt 1.</param>
/// <param name="PassedLater">Required executions whose latest attempt passed after an earlier one.</param>
/// <param name="AttemptNo">The highest latest attempt number among the required executions, or null without attempts.</param>
/// <param name="IsFork">The run's ref comes from a fork, so it is advisory only.</param>
/// <param name="PartialRerun">The run repeats only the failed executions of another run.</param>
public sealed record ScriptRunFacts(
    Guid RunId,
    bool Canceled,
    Guid? RevisionId,
    int RevisionNo,
    DateTimeOffset? FinishedAt,
    string Origin,
    string? TestCommit,
    Guid? EnvironmentRevisionId,
    string ComponentsJson,
    Guid? CaseRevisionId,
    int CaseRevisions,
    int Required,
    int PassedFirst,
    int PassedLater,
    int? AttemptNo,
    bool IsFork = false,
    bool PartialRerun = false);

/// <summary>Reads run facts for script stability inside the caller's tenant transaction.</summary>
public interface IScriptRunFactsReader
{
    /// <summary>One entry per run of <paramref name="runIds"/> found in the project, in no particular order.</summary>
    /// <param name="projectId">The project of the runs.</param>
    /// <param name="testCaseId">The catalogue case the script is linked to; null answers zero executions.</param>
    /// <param name="runIds">The runs to read.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    Task<IReadOnlyList<ScriptRunFacts>> ReadAsync(
        Guid projectId, Guid? testCaseId, IReadOnlyList<Guid> runIds, CancellationToken cancellationToken);
}
