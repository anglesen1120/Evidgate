namespace Evidgate.Modules.Evidence.Contracts;

/// <summary>
/// The call that freezes a run's evidence, made by the run reconciler; Healing also calls it, with no requirements,
/// once a run's late window is closed, to bind late files to their attempts (no revision). It is a cross-module
/// service call, <b>not</b> a Mediator query or command: it runs <b>inside the caller's ambient tenant
/// transaction</b> and never opens, commits or rolls back a transaction, so the caller's rollback undoes the
/// <c>attempt_id</c> resolution it performed.
/// It makes no network call and writes no outbox row.
/// <para>
/// Reading is two statements (the ready artifacts, then the run's reports) and writing is at most one, whatever the number of artifacts or requirements: the
/// <c>ready</c> artifacts of the run are left-joined to <c>case_attempt</c> by <c>(execution_key, attempt_no)</c>, and the
/// pairs that resolved for the first time are persisted by one idempotent <c>UPDATE … WHERE attempt_id IS NULL</c>. A raw
/// report counts only once its parse verdict exists: an unfinished <c>artifact_parse</c> task row or an undispatched
/// parse outbox row keeps it out, reported as the missing requirement instead, because a revision is immutable and the
/// parser may still refuse the bytes.
/// </para>
/// <para>
/// <b>No-mutation contract.</b> A <c>ready</c> artifact's <c>object_key</c> and <c>checksum</c> never change, and its
/// <c>attempt_id</c> is only ever filled from <c>NULL</c>: a second call over the same state returns an equal
/// <see cref="FreezeResult"/> and issues no <c>UPDATE</c>, and a call made after a late artifact turned <c>ready</c> resolves
/// only that artifact's row. 05 alone persists the <c>evidence_revision</c>; nothing here writes it, and a frozen revision is
/// never mutated by a later call.
/// </para>
/// </summary>
public interface IEvidenceFreeze
{
    /// <summary>
    /// Freezes the evidence of <see cref="FreezeRequest.RunId"/>: lists its <c>ready</c> artifacts whose parse has decided with
    /// <c>(execution_key, attempt_no)</c> resolved to <c>case_attempt</c>, reports the pairs that do not resolve as
    /// <see cref="FreezeResult.Orphans"/> (never dropped, never resolved to a wrong attempt, <c>attempt_id</c> stays
    /// null), compares the caller's <see cref="FreezeRequest.Required"/> set with what is <c>ready</c> and returns the gaps in
    /// <see cref="FreezeResult.Missing"/>, plus the deterministic <see cref="FreezeResult.ArtifactSetHash"/>.
    /// <para>
    /// A run the tenant scope cannot see (unknown id, another org, another project) yields no artifacts, so every requirement is
    /// reported missing: missing evidence never reads as complete.
    /// </para>
    /// <para>
    /// <b>Nothing partial is reported.</b> The call is fail-closed on both of its bounds. A run with more than
    /// <see cref="FreezeRequest.MaxReadyArtifacts"/> <c>ready</c> artifacts is refused before anything is written, and the
    /// resolution <c>UPDATE</c> must touch every row the read sent it: when an artifact left <c>ready</c>, or another freeze
    /// resolved the same pair, between the read and the <c>UPDATE</c>, the call throws instead of returning a result that
    /// disagrees with the rows stored. That write is part of the caller's transaction, so the caller's rollback undoes it;
    /// the reconcile retries on the exception and SHOULD serialise freezes of one run (the run row is the natural
    /// lock), so the race stays rare rather than being a policy.
    /// </para>
    /// </summary>
    /// <param name="request">The run and the requirement set the caller resolved from the manifest and policy.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> or an element of its requirements is null.</exception>
    /// <exception cref="ArgumentException">
    /// The request is malformed: an empty run id, more than <see cref="FreezeRequest.MaxRequired"/> requirements, or a
    /// requirement with a bad execution key, kind, reason code or attempt number (a caller bug, never a data condition).
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// No tenant scope is open; a stored <c>attempt_id</c> disagrees with the attempt its <c>(execution_key, attempt_no)</c>
    /// resolves to (an integrity violation; nothing is rewritten); the run has more than
    /// <see cref="FreezeRequest.MaxReadyArtifacts"/> <c>ready</c> artifacts (too large to freeze in one revision; nothing is
    /// written); or the resolution <c>UPDATE</c> resolved fewer rows than it was sent, because an artifact changed during the
    /// freeze — the caller must roll back and retry.
    /// </exception>
    Task<FreezeResult> FreezeAsync(FreezeRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// True while a raw report of the run is still being parsed: a verdict taken now would not have read it, so the
    /// caller waits unless its collection deadline forces the decision.
    /// </summary>
    Task<bool> AwaitsReportAsync(Guid runId, CancellationToken cancellationToken);
}

/// <summary>What the caller asks to freeze.</summary>
/// <param name="RunId">The run whose evidence is frozen; it must be visible to the caller's tenant scope.</param>
/// <param name="Required">
/// The artifacts the caller requires, resolved by 05/03 from the manifest and policy: 06 compares against this set and never
/// decides which artifacts a case needs. Empty means nothing is required.
/// </param>
public sealed record FreezeRequest(Guid RunId, IReadOnlyList<RequiredArtifactSpec> Required)
{
    /// <summary>The largest requirement set one call accepts; the comparison is in memory over the single read.</summary>
    public const int MaxRequired = 10_000;

    /// <summary>
    /// The largest number of <c>ready</c> artifacts one freeze accepts in a run. The read stops one row past it, so a
    /// run above the bound is refused as a whole (fail closed: nothing is written, no partial revision is produced)
    /// rather than being silently truncated. It bounds one call's memory and one reconciliation's work.
    /// </summary>
    public const int MaxReadyArtifacts = 50_000;
}

/// <summary>One required artifact: a <c>ready</c> artifact of <see cref="Kind"/> must exist for the execution.</summary>
/// <param name="ExecutionKey">The planned execution's key, sha256 hex: <c>^[0-9a-f]{64}$</c>.</param>
/// <param name="Kind">The artifact kind; one of the closed list the <c>artifact</c> table accepts.</param>
/// <param name="ReasonCode">
/// The <c>missing[]</c> code the caller wants reported when the requirement is not met; forwarded verbatim in
/// <see cref="MissingReason.Code"/>. Shape <c>^[a-z][a-z0-9_]{0,63}$</c>; 06 does not invent codes.
/// </param>
/// <param name="AttemptNo">
/// The attempt the artifact must belong to, or null when an artifact of any recorded attempt of the execution satisfies the
/// requirement. When given it is <c>&gt;= 1</c>.
/// </param>
public sealed record RequiredArtifactSpec(string ExecutionKey, string Kind, string ReasonCode, int? AttemptNo = null);

/// <summary>The frozen evidence of one run.</summary>
/// <param name="Ready">
/// The <c>ready</c> artifacts whose <c>(execution_key, attempt_no)</c> resolved to a <c>case_attempt</c>, ordered by
/// <c>(execution_key, attempt_no, kind, artifact id)</c> so the artifacts of one attempt are adjacent.
/// <c>execution_key</c>, <c>kind</c> and the lower-case <c>D</c> text of the id compare ordinally, <c>attempt_no</c> numerically.
/// </param>
/// <param name="Orphans">
/// The <c>ready</c> artifacts whose pair has no <c>case_attempt</c>, same order. Each contributes one
/// <see cref="MissingReason"/> with code <see cref="FreezeCodes.ArtifactMissing"/> to <see cref="Missing"/>.
/// </param>
/// <param name="Missing">
/// The gaps: one <see cref="MissingSource.Orphan"/> reason per orphan, then one <see cref="MissingSource.Requirement"/> reason per
/// unmet requirement. Deterministically ordered; empty means the evidence is complete as far as 06 can tell.
/// </param>
/// <param name="ArtifactSetHash">
/// <c>sha256:&lt;hex&gt;</c> of the RFC 8785 canonical JSON of the ready set — resolved and orphaned artifacts together — as an
/// array of <c>{artifact_id, object_key, checksum}</c> ordered by <c>(execution_key, attempt_no, kind, id)</c>. It is independent of
/// database row order and excludes <c>attempt_id</c>, so resolving an orphan later does not change it.
/// </param>
public sealed record FreezeResult(
    IReadOnlyList<FrozenArtifact> Ready,
    IReadOnlyList<OrphanArtifact> Orphans,
    IReadOnlyList<MissingReason> Missing,
    string ArtifactSetHash);

/// <summary>A <c>ready</c> artifact bound to its <c>case_attempt</c>.</summary>
/// <param name="ArtifactId">The artifact id.</param>
/// <param name="ExecutionKey">The planned execution's key.</param>
/// <param name="AttemptNo">The attempt number, <c>&gt;= 1</c>.</param>
/// <param name="AttemptId">The <c>case_attempt</c> id, resolved server-side from <c>(execution_key, attempt_no)</c> and persisted.</param>
/// <param name="Kind">The artifact kind.</param>
/// <param name="ObjectKey">The server-chosen final object key.</param>
/// <param name="Checksum">The <c>sha256:&lt;hex&gt;</c> content address.</param>
/// <param name="Sensitivity">The artifact's sensitivity (<c>normal</c> or <c>sensitive</c>).</param>
public sealed record FrozenArtifact(
    Guid ArtifactId,
    string ExecutionKey,
    int AttemptNo,
    Guid AttemptId,
    string Kind,
    string ObjectKey,
    string Checksum,
    string Sensitivity);

/// <summary>A <c>ready</c> artifact whose <c>(execution_key, attempt_no)</c> has no <c>case_attempt</c>; its <c>attempt_id</c> stays null.</summary>
/// <param name="ArtifactId">The artifact id.</param>
/// <param name="ExecutionKey">The execution key the artifact named at upload.</param>
/// <param name="AttemptNo">The attempt number the artifact named at upload.</param>
/// <param name="Kind">The artifact kind.</param>
/// <param name="ObjectKey">The server-chosen final object key.</param>
/// <param name="Checksum">The <c>sha256:&lt;hex&gt;</c> content address.</param>
/// <param name="Sensitivity">The artifact's sensitivity.</param>
public sealed record OrphanArtifact(
    Guid ArtifactId,
    string ExecutionKey,
    int AttemptNo,
    string Kind,
    string ObjectKey,
    string Checksum,
    string Sensitivity);

/// <summary>Why a <see cref="MissingReason"/> exists: the two gap classes the contract keeps distinct.</summary>
public enum MissingSource
{
    /// <summary>A <c>ready</c> artifact with no <c>case_attempt</c> for its pair; code <see cref="FreezeCodes.ArtifactMissing"/>.</summary>
    Orphan = 0,

    /// <summary>A caller-required artifact with no <c>ready</c> artifact bound to a recorded attempt; code is the requirement's own.</summary>
    Requirement = 1,

    /// <summary>An uploaded report whose results were not read; code <see cref="FreezeCodes.ArtifactMissing"/>.</summary>
    Report = 2,
}

/// <summary>One entry of <see cref="FreezeResult.Missing"/>, 05 maps <see cref="Code"/> straight into <c>evidence_revision.missing[]</c>.</summary>
/// <param name="Code">The code: <see cref="FreezeCodes.ArtifactMissing"/> for an orphan, the requirement's <see cref="RequiredArtifactSpec.ReasonCode"/> otherwise.</param>
/// <param name="Source">Whether an orphan, an unmet requirement or an unread report produced the entry.</param>
/// <param name="ExecutionKey">The execution the gap belongs to.</param>
/// <param name="Kind">The artifact kind concerned.</param>
/// <param name="AttemptNo">The attempt number concerned; null only for a requirement that accepts any attempt.</param>
/// <param name="ArtifactId">The orphan's artifact id; null for a requirement gap.</param>
public sealed record MissingReason(
    string Code,
    MissingSource Source,
    string ExecutionKey,
    string Kind,
    int? AttemptNo,
    Guid? ArtifactId);

/// <summary>
/// The only <c>missing[]</c> code 06 originates; every other code is forwarded from the caller's requirement.
/// The vocabulary itself is the reconciler's closed list (the <c>evidence_revision_missing_check</c> CHECK), and its
/// plan-coverage member <c>missing_result</c> is one 06 can never produce: a planned execution with no status is the
/// reconciler's observation, not an artifact gap, so no constant here names it.
/// </summary>
public static class FreezeCodes
{
    /// <summary>The <c>artifact_missing</c> code.</summary>
    public const string ArtifactMissing = "artifact_missing";
}
