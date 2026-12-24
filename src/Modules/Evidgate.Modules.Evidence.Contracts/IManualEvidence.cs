using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Evidence.Contracts;

/// <summary>The run case a manual result file may be uploaded to, held under its run's lock.</summary>
/// <param name="ProjectId">The project of the run, which the file belongs to.</param>
public sealed record ManualRunUploadSlot(Guid ProjectId);

/// <summary>
/// Answers whether a run case can take a file. The module that owns manual runs implements it: an upload has no CI
/// producer slot, so the open run case is its owner.
/// </summary>
public interface IManualRunUploadSlots
{
    /// <summary>
    /// Locks the run row in the caller's open transaction, so a close and an upload wait for each other. Fails as
    /// not found for an unknown run or case or one outside the caller's project scope, and as a 409
    /// <c>manual_run_closed</c> for a closed run.
    /// </summary>
    /// <param name="orgId">The tenant.</param>
    /// <param name="runId">The manual run.</param>
    /// <param name="runCaseId">The pinned case of that run.</param>
    /// <param name="cancellationToken">Cancels the statements.</param>
    ValueTask<Result<ManualRunUploadSlot>> LockOpenAsync(
        Guid orgId,
        Guid runId,
        Guid runCaseId,
        CancellationToken cancellationToken);
}

/// <summary>One stored file of a manual run case, without any way to reach its bytes.</summary>
/// <param name="ArtifactId">The artifact.</param>
/// <param name="RunCaseId">The run case that owns it.</param>
/// <param name="Kind">One of <see cref="ArtifactKinds"/>.</param>
/// <param name="Bytes">The verified size; null until the upload is completed.</param>
/// <param name="State">The artifact lifecycle state.</param>
/// <param name="ScanState">The secret-scan state; null until the upload is completed.</param>
/// <param name="Sha256">The declared <c>sha256:</c> digest, verified against the bytes once the state is <c>ready</c>.</param>
/// <param name="FileName">The uploader's file name, user text: shown to an authorised reader, never logged.</param>
public sealed record ManualEvidenceFile(
    Guid ArtifactId,
    Guid RunCaseId,
    string Kind,
    long? Bytes,
    string State,
    string? ScanState,
    string Sha256,
    string? FileName);

/// <summary>Reads manual result files by id, one statement for any number of them.</summary>
public interface IManualEvidenceFiles
{
    /// <summary>
    /// The files among <paramref name="artifactIds"/> that belong to a manual run case of this project, in the
    /// caller's open tenant transaction. Any other id is simply absent from the answer.
    /// </summary>
    /// <param name="orgId">The tenant.</param>
    /// <param name="projectId">The project the files must belong to.</param>
    /// <param name="artifactIds">The ids to read.</param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    ValueTask<IReadOnlyList<ManualEvidenceFile>> ReadAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyCollection<Guid> artifactIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// <see cref="ReadAsync"/> with each row share-locked until the caller's transaction ends, so a file that is
    /// about to be named by a result cannot change state or be purged first.
    /// </summary>
    /// <param name="orgId">The tenant.</param>
    /// <param name="projectId">The project the files must belong to.</param>
    /// <param name="artifactIds">The ids to lock.</param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    ValueTask<IReadOnlyList<ManualEvidenceFile>> LockAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyCollection<Guid> artifactIds,
        CancellationToken cancellationToken);
}
