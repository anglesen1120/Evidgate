namespace Evidgate.Modules.Evidence.Domain;

/// <summary>The closed list of <c>artifact.sensitivity</c> and <c>artifact_kind_policy.default_sensitivity</c> (00 §7).</summary>
internal static class ArtifactSensitivity
{
    /// <summary>No masking is required before the artifact is served.</summary>
    public const string Normal = "normal";

    /// <summary>Carries personal data; reads are gated by 06.2.1.</summary>
    public const string Sensitive = "sensitive";

    /// <summary>The two sensitivities of the 00 §7 contract.</summary>
    public static readonly IReadOnlyList<string> All = [Normal, Sensitive];

    /// <summary>True when <paramref name="value"/> is one of the two contract sensitivities.</summary>
    public static bool IsKnown(string? value) => value is not null && All.Contains(value, StringComparer.Ordinal);

    /// <summary>The sensitivity, or an <see cref="ArgumentOutOfRangeException"/> when it is outside the closed list (C6).</summary>
    public static string Ensure(string value) =>
        IsKnown(value)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "sensitivity is outside the 00 §7 closed list (06.1.1 §4)");

    /// <summary>
    /// The sensitivity a minted artifact of <paramref name="kind"/> may have: an <c>a11y_snapshot</c> is always
    /// <see cref="Sensitive"/> whatever the producer or the project row says, every other kind keeps
    /// <paramref name="sensitivity"/>. Every insert and the kind-policy resolution go through this one rule.
    /// </summary>
    /// <param name="kind">The artifact's kind.</param>
    /// <param name="sensitivity">The sensitivity the producer or the project row asked for.</param>
    public static string Floor(string kind, string sensitivity) =>
        string.Equals(kind, ArtifactKind.A11ySnapshot, StringComparison.Ordinal) ? Sensitive : sensitivity;

    /// <summary>
    /// The static per-kind fallback a minted artifact inherits when the project has no <c>artifact_kind_policy</c>
    /// row for its kind. <c>trace</c>, <c>dom_snapshot</c>, <c>a11y_snapshot</c> and <c>patch</c> carry request
    /// bodies, cookies or page text, and both requirement kinds carry customer documents that may hold personal
    /// data, so all of those default to <see cref="Sensitive"/>; <c>video</c>, <c>screenshot</c>, <c>raw_report</c>
    /// and <c>ui_hierarchy</c> default to <see cref="Normal"/>. A project may lower a default-<c>sensitive</c> kind
    /// to <c>normal</c> only through the audited
    /// <c>PUT /v1/projects/{p}/artifact-kind-policy/{kind}</c> override, never by omission.
    /// </summary>
    /// <param name="kind">One of <see cref="ArtifactKind.All"/>.</param>
    /// <returns>The kind's default sensitivity.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The kind is outside the closed list.</exception>
    public static string ForKind(string kind) =>
        ArtifactKind.Ensure(kind) switch
        {
            ArtifactKind.Trace or ArtifactKind.DomSnapshot or ArtifactKind.A11ySnapshot or ArtifactKind.Patch
                or ArtifactKind.RequirementDocument or ArtifactKind.RequirementImage => Sensitive,
            _ => Normal,
        };
}

/// <summary>
/// The write-model row of <c>public.artifact</c> (migration 0028, 06.1.1-T1): one stored evidence artifact whose
/// object key is minted only by the server. No property carries a <c>set</c> or <c>init</c> accessor (00 §5.5 C6),
/// so the write model cannot be mutated after construction; EF Core binds the row through this constructor and the
/// compiler-generated backing fields, and the closed lists of <c>kind</c>/<c>sensitivity</c>/<c>scan_state</c>/<c>state</c>
/// are enforced here as well as by the migration's CHECK constraints (C6).
/// </summary>
internal sealed partial class Artifact
{
    /// <summary>Materialises one artifact (EF Core constructor binding, 00 §5.5 C4).</summary>
    public Artifact(
        Guid id,
        Guid orgId,
        Guid projectId,
        Guid? runId,
        string? executionKey,
        int? attemptNo,
        string kind,
        string objectKey,
        string mediaType,
        string checksum,
        string sensitivity,
        Guid? attemptId = null,
        long? bytes = null,
        string? scanState = null,
        string? state = null,
        DateTimeOffset? expiresAt = null,
        string? failureCode = null,
        int version = 1,
        DateTimeOffset createdAt = default,
        DateTimeOffset updatedAt = default,
        string? ownerCredentialId = null,
        string? fileName = null,
        Guid? manualRunId = null,
        Guid? manualRunCaseId = null,
        Guid? generatedScriptId = null,
        short[]? scriptStepNos = null)
    {
        var ensuredKind = ArtifactKind.Ensure(kind);
        var runless = executionKey is null && attemptNo is null && attemptId is null;
        var ownerOk = generatedScriptId is null
            ? scriptStepNos is null && OwnerFits(ensuredKind, runId, runless, manualRunCaseId)
            : runId is null && runless && manualRunCaseId is null
                && ScriptOwnerFits(ensuredKind, sensitivity, scriptStepNos);
        if (!ownerOk || (manualRunId is null) != (manualRunCaseId is null))
        {
            throw new ArgumentException(
                "a run-less artifact is a requirement input, a patch, a manual result file or a generated script's file with no execution key, attempt number or attempt",
                nameof(runId));
        }

        Id = id;
        OrgId = orgId;
        ProjectId = projectId;
        RunId = runId;
        ExecutionKey = executionKey;
        AttemptNo = attemptNo;
        AttemptId = attemptId;
        Kind = ensuredKind;
        ObjectKey = objectKey;
        MediaType = mediaType;
        Bytes = bytes;
        Checksum = checksum;
        Sensitivity = ArtifactSensitivity.Ensure(sensitivity);
        ScanState = ArtifactScanState.EnsureIfSet(scanState);
        State = ArtifactState.EnsureIfSet(state);
        ExpiresAt = expiresAt;
        FailureCode = failureCode;
        Version = version;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
        OwnerCredentialId = ownerCredentialId;
        FileName = fileName;
        ManualRunId = manualRunId;
        ManualRunCaseId = manualRunCaseId;
        GeneratedScriptId = generatedScriptId;
        ScriptStepNos = scriptStepNos;
    }

    /// <summary>
    /// A new manual result file row: a member's screenshot, video or trace for one run case of an open manual run.
    /// It belongs to the project and to that run case, and to no CI run; the caller has resolved the kind policy
    /// and minted the input-form object key.
    /// </summary>
    /// <param name="id">The artifact's own UUIDv7 id.</param>
    /// <param name="orgId">The owning organization.</param>
    /// <param name="projectId">The project of the run.</param>
    /// <param name="manualRunId">The manual run the file belongs to.</param>
    /// <param name="manualRunCaseId">The pinned case of that run.</param>
    /// <param name="kind">One of <see cref="ArtifactKind.ManualEvidenceKinds"/>.</param>
    /// <param name="objectKey">The server-chosen key.</param>
    /// <param name="mediaType">The declared media type.</param>
    /// <param name="declaredBytes">The declared size, compared at completion.</param>
    /// <param name="checksum">The declared content address.</param>
    /// <param name="sensitivity">The policy's default sensitivity for the kind.</param>
    /// <param name="fileName">The cleaned file name, or null.</param>
    /// <param name="ownerCredentialId">The upload's owner, <c>user:&lt;userId&gt;</c>.</param>
    public static Artifact CreateManual(
        Guid id,
        Guid orgId,
        Guid projectId,
        Guid manualRunId,
        Guid manualRunCaseId,
        string kind,
        string objectKey,
        string mediaType,
        long declaredBytes,
        string checksum,
        string sensitivity,
        string? fileName,
        string ownerCredentialId) =>
        new(
            id,
            orgId,
            projectId,
            runId: null,
            executionKey: null,
            attemptNo: null,
            kind,
            objectKey,
            mediaType,
            checksum,
            sensitivity,
            bytes: declaredBytes,
            scanState: ArtifactScanState.Pending,
            state: ArtifactState.PendingUpload,
            ownerCredentialId: ownerCredentialId,
            fileName: fileName,
            manualRunId: manualRunId,
            manualRunCaseId: manualRunCaseId);

    /// <summary>
    /// A new requirement input row: a member's upload of a requirement document or image, belonging to a project
    /// and to no run. The caller has resolved the kind policy, minted the input object key with
    /// <see cref="ArtifactKeyMinter.Input"/> and recorded the owner as <c>user:&lt;userId&gt;</c>.
    /// </summary>
    /// <param name="id">The artifact's own UUIDv7 id.</param>
    /// <param name="orgId">The owning organization.</param>
    /// <param name="projectId">The owning project.</param>
    /// <param name="kind"><see cref="ArtifactKind.RequirementDocument"/> or <see cref="ArtifactKind.RequirementImage"/>.</param>
    /// <param name="objectKey">The server-chosen input key.</param>
    /// <param name="mediaType">The declared media type.</param>
    /// <param name="declaredBytes">The declared size, stored and compared at completion.</param>
    /// <param name="checksum">The declared content address, <c>sha256:&lt;64 hex&gt;</c>.</param>
    /// <param name="sensitivity">The policy's default sensitivity for the kind.</param>
    /// <param name="fileName">The cleaned file name, or null when the request carried none.</param>
    /// <param name="ownerCredentialId">The upload's owner, <c>user:&lt;userId&gt;</c>.</param>
    public static Artifact CreateInput(
        Guid id,
        Guid orgId,
        Guid projectId,
        string kind,
        string objectKey,
        string mediaType,
        long declaredBytes,
        string checksum,
        string sensitivity,
        string? fileName,
        string ownerCredentialId) =>
        new(
            id,
            orgId,
            projectId,
            runId: null,
            executionKey: null,
            attemptNo: null,
            kind,
            objectKey,
            mediaType,
            checksum,
            sensitivity,
            bytes: declaredBytes,
            scanState: ArtifactScanState.Pending,
            state: ArtifactState.PendingUpload,
            ownerCredentialId: ownerCredentialId,
            fileName: fileName);

    /// <summary>
    /// The <c>pending_upload|uploaded → ready</c> transition of 06.1.2 §6 (AC4), returned as a new row (C6: no
    /// property carries a setter): the length the store reported for the verified object, the masking scan
    /// awaiting its turn (T19) and no failure code. <c>object_key</c> is unchanged — the row already holds the
    /// final key (06.1.2-T1 decision 7), and it is the one column migration 0028 does not grant the app role.
    /// </summary>
    /// <param name="verifiedBytes">The stored length <c>HEAD</c> reported for the verified object.</param>
    public Artifact MarkReady(long? verifiedBytes)
    {
        EnsureTransition(ArtifactState.Ready);

        return Copy(Sensitivity, verifiedBytes, ArtifactScanState.Pending, ArtifactState.Ready, ExpiresAt, failureCode: null);
    }

    /// <summary>
    /// Moves the row to <paramref name="next"/> along the 00 §8.4 allow-list (<see cref="ArtifactState.IsAllowedMove"/>),
    /// keeping every other column. The named transitions below add their own columns and use the same check, so there
    /// is one allow-list in the aggregate and the same one in the <c>artifact_guard_transition</c> trigger (0095).
    /// </summary>
    /// <param name="next">One of <see cref="ArtifactState.All"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside the closed list.</exception>
    /// <exception cref="InvalidOperationException">The move is not an edge of the state machine.</exception>
    public Artifact TransitionTo(string next)
    {
        ArtifactState.Ensure(next);
        EnsureTransition(next);

        return Copy(Sensitivity, Bytes, ScanState, next, ExpiresAt, FailureCode);
    }

    /// <summary>Throws when <paramref name="next"/> is not a legal move from the row's current state.</summary>
    /// <param name="next">The state the caller is about to write.</param>
    private void EnsureTransition(string next)
    {
        if (!ArtifactState.IsAllowedMove(State, next))
        {
            throw new InvalidOperationException($"artifact state {State} cannot move to {next}");
        }
    }

    /// <summary>
    /// The <c>pending_upload|uploaded → rejected</c> transition of 06.1.2 §6 (AC3): the object never became
    /// evidence, so the row keeps the size it declared and carries the reason. Terminal (00 §8.4); the 0028
    /// <c>artifact_failure_code_check</c> bounds the code's length, which is checked here so a value the database
    /// would refuse never reaches a statement (C6).
    /// <para>
    /// The <c>artifact_parse</c> task's verdict (06.3.6-T1.4) is the same transition from <c>ready</c>: an artifact
    /// whose bytes no longer parse cannot stay evidence, so it keeps its size, checksum, key and scan state and gains
    /// one reason — a <c>parse_*</c> code, <c>too_large</c>, or the child's own reason word. Reusing this member is
    /// deliberate — a second rejection shape would be a second place for the state's invariants to drift.
    /// </para>
    /// </summary>
    /// <param name="failureCode">One of the <see cref="ArtifactFailureCode"/> reasons.</param>
    public Artifact MarkRejected(string failureCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(failureCode.Length, 128);
        EnsureTransition(ArtifactState.Rejected);

        return Copy(Sensitivity, Bytes, ScanState, ArtifactState.Rejected, ExpiresAt, failureCode);
    }

    /// <summary>
    /// The masking scan's <c>pending → clean|flagged</c> transition: a clean artifact keeps the sensitivity it was
    /// minted with, a flagged one is raised to <c>sensitive</c> so every read path gates it. Refuses to run twice, and
    /// refuses <c>pending</c> as a target, because the scan is the only writer of this column and a second write would
    /// mean a second scan of bytes that may already be gone.
    /// </summary>
    /// <param name="scanState">One of <see cref="ArtifactScanState.Clean"/> or <see cref="ArtifactScanState.Flagged"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside the closed list.</exception>
    /// <exception cref="InvalidOperationException">The row is not awaiting its scan.</exception>
    public Artifact MarkScanned(string scanState)
    {
        var next = ArtifactScanState.Ensure(scanState);

        if (string.Equals(next, ArtifactScanState.Pending, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("the masking scan cannot leave an artifact pending");
        }

        if (!string.Equals(ScanState, ArtifactScanState.Pending, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("the artifact is not awaiting its masking scan, so it is not scanned twice");
        }

        return Copy(
            string.Equals(next, ArtifactScanState.Flagged, StringComparison.Ordinal)
                ? ArtifactSensitivity.Sensitive
                : Sensitivity,
            Bytes,
            next,
            State,
            ExpiresAt,
            FailureCode);
    }

    /// <summary>
    /// The <c>ready → pending_delete</c> transition the retention sweep and the secret-scan rejection both take
    /// (00 §8.4, T57(b)): the artifact stops being evidence and the deletion job removes its object like any other
    /// pending deletion. Refuses every other source state, so a rejection can never be written as an illegal move.
    /// </summary>
    /// <param name="failureCode">The reason the artifact leaves evidence, e.g. <see cref="ArtifactFailureCode.SecretRejected"/>.</param>
    /// <exception cref="ArgumentException">The code is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The code is longer than the column's bound.</exception>
    /// <exception cref="InvalidOperationException">The row is not <c>ready</c>.</exception>
    public Artifact MarkPendingDelete(string failureCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(failureCode.Length, 128);

        if (!string.Equals(State, ArtifactState.Ready, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("only a ready artifact moves to pending_delete");
        }

        return Copy(Sensitivity, Bytes, ScanState, ArtifactState.PendingDelete, ExpiresAt, failureCode);
    }

    /// <summary>
    /// The next row this aggregate's transition returns: every immutable member carried over, the six lifecycle values
    /// taken from the caller. One place builds a transitioned row, so a new lifecycle column cannot be forgotten in
    /// one transition and carried in another.
    /// </summary>
    /// <param name="sensitivity">The row's <c>sensitivity</c>.</param>
    /// <param name="bytes">The row's stored length, or <see langword="null"/> while unknown.</param>
    /// <param name="scanState">The row's <c>scan_state</c>; null lets the column default apply.</param>
    /// <param name="state">The row's <c>state</c>; null lets the column default apply.</param>
    /// <param name="expiresAt">The retention deadline, or <see langword="null"/> while unset.</param>
    /// <param name="failureCode">The reason the row carries, or <see langword="null"/> when it carries none.</param>
    private Artifact Copy(
        string sensitivity,
        long? bytes,
        string? scanState,
        string? state,
        DateTimeOffset? expiresAt,
        string? failureCode) => new(
        Id,
        OrgId,
        ProjectId,
        RunId,
        ExecutionKey,
        AttemptNo,
        Kind,
        ObjectKey,
        MediaType,
        Checksum,
        sensitivity,
        attemptId: AttemptId,
        bytes: bytes,
        scanState: scanState,
        state: state,
        expiresAt: expiresAt,
        failureCode: failureCode,
        version: Version,
        createdAt: CreatedAt,
        updatedAt: UpdatedAt,
        ownerCredentialId: OwnerCredentialId,
        fileName: FileName,
        manualRunId: ManualRunId,
        manualRunCaseId: ManualRunCaseId,
        generatedScriptId: GeneratedScriptId,
        scriptStepNos: ScriptStepNos);

    /// <summary>UUIDv7 id (00 §7).</summary>
    public Guid Id { get; }

    /// <summary>RLS scope (00 §5.4).</summary>
    public Guid OrgId { get; }

    /// <summary>The project the artifact belongs to.</summary>
    public Guid ProjectId { get; }

    /// <summary>
    /// The run the artifact was captured in, or null for a requirement input, a patch, a manual result file or a
    /// generated script's file, which belong to their project and to no run.
    /// </summary>
    public Guid? RunId { get; }

    /// <summary>The attempt's execution key, sha256 hex (00 §7); null on a requirement-input artifact.</summary>
    public string? ExecutionKey { get; }

    /// <summary>The attempt number within the execution key; null on a requirement-input artifact.</summary>
    public int? AttemptNo { get; }

    /// <summary>The resolved attempt, written at evidence freeze; null at mint (T17).</summary>
    public Guid? AttemptId { get; }

    /// <summary>One of <see cref="ArtifactKind.All"/> (00 §7).</summary>
    public string Kind { get; }

    /// <summary>The server-minted object key, unique per org (FR-06-1).</summary>
    public string ObjectKey { get; }

    /// <summary>The declared media type.</summary>
    public string MediaType { get; }

    /// <summary>The declared size in bytes, or null when unknown at mint.</summary>
    public long? Bytes { get; }

    /// <summary>The declared content address, <c>sha256:&lt;64 hex&gt;</c>.</summary>
    public string Checksum { get; }

    /// <summary>One of <see cref="ArtifactSensitivity.All"/> (00 §7).</summary>
    public string Sensitivity { get; }

    /// <summary>One of <see cref="ArtifactScanState.All"/>; null lets the <c>pending</c> default apply (T19).</summary>
    public string? ScanState { get; }

    /// <summary>One of <see cref="ArtifactState.All"/>; null lets the <c>pending_upload</c> default apply (00 §8.4).</summary>
    public string? State { get; }

    /// <summary>Retention deadline, read by the 06.4.x sweeper; null until set.</summary>
    public DateTimeOffset? ExpiresAt { get; }

    /// <summary>The failure code of a rejected artifact; null otherwise.</summary>
    public string? FailureCode { get; }

    /// <summary>
    /// The stable ingest-token id that minted the row, or null for a row minted before the column existed. It is
    /// written once at insert and sits outside the app role's UPDATE grant, so no transition can change it.
    /// </summary>
    public string? OwnerCredentialId { get; }

    /// <summary>
    /// The cleaned file name of a requirement-input upload; null otherwise and when the request carried none.
    /// </summary>
    public string? FileName { get; }

    /// <summary>The manual run a manual result file belongs to; null on every other row.</summary>
    public Guid? ManualRunId { get; }

    /// <summary>The pinned case of that manual run that owns the file; null on every other row.</summary>
    public Guid? ManualRunCaseId { get; }

    /// <summary>The generated script that owns a page file; null on every other row.</summary>
    public Guid? GeneratedScriptId { get; }

    /// <summary>The numbers of the script's steps that were bound on the file's page; null on every other row.</summary>
    public short[]? ScriptStepNos { get; }

    /// <summary>Optimistic-concurrency token (00 §7); the trigger owns the increment.</summary>
    public int Version { get; }

    /// <summary>Commit timestamp (00 §7).</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Last write, UTC; the trigger owns it (00 §7).</summary>
    public DateTimeOffset UpdatedAt { get; }
}
