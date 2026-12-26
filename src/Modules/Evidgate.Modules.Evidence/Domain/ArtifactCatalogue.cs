using Evidgate.Modules.Evidence.Contracts;

namespace Evidgate.Modules.Evidence.Domain;

/// <summary>
/// The closed list of <c>artifact.kind</c>: the CHECK constraint of migration 0028 and this type carry the same
/// vocabulary, so a kind the database would refuse never reaches a statement. The list itself is the contract's
/// <see cref="ArtifactKinds"/>, because callers outside this module resolve requirements against it too.
/// </summary>
internal static class ArtifactKind
{
    /// <summary>A Playwright trace archive.</summary>
    public const string Trace = ArtifactKinds.Trace;

    /// <summary>A recorded video of the attempt.</summary>
    public const string Video = ArtifactKinds.Video;

    /// <summary>A screenshot of the page or app under test.</summary>
    public const string Screenshot = ArtifactKinds.Screenshot;

    /// <summary>A raw runner report.</summary>
    public const string RawReport = ArtifactKinds.RawReport;

    /// <summary>A serialised DOM snapshot.</summary>
    public const string DomSnapshot = ArtifactKinds.DomSnapshot;

    /// <summary>An accessibility snapshot.</summary>
    public const string A11ySnapshot = ArtifactKinds.A11ySnapshot;

    /// <summary>A patch of the code under test.</summary>
    public const string Patch = ArtifactKinds.Patch;

    /// <summary>A UI hierarchy dump.</summary>
    public const string UiHierarchy = ArtifactKinds.UiHierarchy;

    /// <summary>A requirement document (DOCX or PDF) uploaded for test generation.</summary>
    public const string RequirementDocument = ArtifactKinds.RequirementDocument;

    /// <summary>A requirement image uploaded for test generation.</summary>
    public const string RequirementImage = ArtifactKinds.RequirementImage;

    /// <summary>The ten kinds of the contract, in contract order.</summary>
    public static readonly IReadOnlyList<string> All = ArtifactKinds.All;

    /// <summary>True when <paramref name="kind"/> is one of the ten contract kinds.</summary>
    public static bool IsKnown(string? kind) => ArtifactKinds.IsKnown(kind);

    /// <summary>The two requirement kinds a member uploads as a project input, in contract order.</summary>
    public static readonly IReadOnlyList<string> InputKinds = [RequirementDocument, RequirementImage];

    /// <summary>True when <paramref name="kind"/> is one of the two requirement-input kinds.</summary>
    public static bool IsRequirement(string? kind) =>
        string.Equals(kind, RequirementDocument, StringComparison.Ordinal)
        || string.Equals(kind, RequirementImage, StringComparison.Ordinal);

    /// <summary>The three kinds a tester may attach to a manual result.</summary>
    public static readonly IReadOnlyList<string> ManualEvidenceKinds = [Screenshot, Video, Trace];

    /// <summary>True when <paramref name="kind"/> is one a tester may attach to a manual result.</summary>
    public static bool IsManualEvidence(string? kind) =>
        kind is not null && ManualEvidenceKinds.Contains(kind, StringComparer.Ordinal);

    /// <summary>The two kinds <c>evidgate generate</c> stores for a generated script's pages.</summary>
    public static readonly IReadOnlyList<string> ScriptFileKinds = [A11ySnapshot, Screenshot];

    /// <summary>True when <paramref name="kind"/> is one a generated script may own.</summary>
    public static bool IsScriptFile(string? kind) =>
        kind is not null && ScriptFileKinds.Contains(kind, StringComparer.Ordinal);

    /// <summary>The kind, or an <see cref="ArgumentOutOfRangeException"/> when it is outside the closed list (C6).</summary>
    public static string Ensure(string kind) =>
        IsKnown(kind)
            ? kind
            : throw new ArgumentOutOfRangeException(nameof(kind), kind, "kind is outside the 00 §7 closed list (06.1.1 §4)");
}

/// <summary>The closed list of <c>artifact.scan_state</c> (00 §7, T19): the masking scan starts at <c>pending</c>.</summary>
internal static class ArtifactScanState
{
    /// <summary>Not scanned yet; the state a minted row starts in (T19).</summary>
    public const string Pending = "pending";

    /// <summary>Scanned and no secret was found.</summary>
    public const string Clean = "clean";

    /// <summary>Scanned and a secret was found; the read path gates it.</summary>
    public const string Flagged = "flagged";

    /// <summary>The three scan states of the 00 §7 contract.</summary>
    public static readonly IReadOnlyList<string> All = [Pending, Clean, Flagged];

    /// <summary>True when <paramref name="value"/> is one of the three contract scan states.</summary>
    public static bool IsKnown(string? value) => value is not null && All.Contains(value, StringComparer.Ordinal);

    /// <summary>
    /// The scan state, or an <see cref="ArgumentOutOfRangeException"/> when it is outside the closed list (C6).
    /// Null is allowed: the column carries the <c>pending</c> default and the database fills it (06.1.1 §6).
    /// </summary>
    public static string? EnsureIfSet(string? value) =>
        value is null || IsKnown(value)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "scan_state is outside the 00 §7 closed list (06.1.1 §4)");

    /// <summary>The scan state, or an <see cref="ArgumentOutOfRangeException"/> when it is outside the closed list.</summary>
    /// <param name="value">The candidate scan state.</param>
    public static string Ensure(string value) =>
        IsKnown(value)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "scan_state is outside the 00 §7 closed list (06.1.1 §4)");
}

/// <summary>
/// The reason codes 06.1.2's <c>complete</c> writes into <c>artifact.failure_code</c> when it refuses an upload
/// (06.1.2 §2 AC3/AC5, §5): the object never became evidence. The column's CHECK only bounds the length
/// (migration 0028: <c>char_length between 1 and 128</c>), so this type carries the vocabulary and is the SLI's
/// <c>failure_code</c> dimension (06.1.2 §8). Every code is also a committed 200, never an error response. The
/// <c>parse_*</c> codes are written later by the <c>artifact_parse</c> task (06.3.6 AC3), on an artifact that had
/// become <c>ready</c>: the same column, the same 1-128 bound, no new status. That task also writes
/// <see cref="TooLarge"/> there, when the stored object no longer fits the kind's cap, and — for a rejection the child
/// reported itself — one of the profile's reason words (<c>ParsingFailureReason</c>: <c>dtd_prohibited</c>,
/// <c>unsafe_entry_name</c>, <c>size_exceeded</c>, …), which is why the codes this type names are not the column's
/// whole vocabulary.
/// </summary>
internal static class ArtifactFailureCode
{
    /// <summary>The store reported a length other than the declared one (T18's signed <c>Content-Length</c> is the first line of defence).</summary>
    public const string SizeMismatch = "size_mismatch";

    /// <summary>The store's SHA-256 does not match the declared checksum, or it records none (not verified, fail closed).</summary>
    public const string ChecksumMismatch = "checksum_mismatch";

    /// <summary>The declared media type is not one the kind policy accepts.</summary>
    public const string MediaTypeMismatch = "media_type_mismatch";

    /// <summary>
    /// The object is larger than the kind policy's <c>max_bytes</c>. Written by <c>complete</c> when the stored object
    /// exceeds the declared cap (06.1.2-T1) and by the <c>artifact_parse</c> task when the capped read refuses to
    /// truncate it (06.3.6-T1.4): retrying cannot shrink the object, so that read is a verdict and no child runs.
    /// </summary>
    public const string TooLarge = "too_large";

    /// <summary>
    /// The artifact carried more report entries than the configured cap admits
    /// (<c>ParsingFailure.CasesExceeded</c>): the report is a verdict, not a retry, because the document cannot
    /// shrink itself.
    /// </summary>
    public const string CapExceeded = "cap_exceeded";

    /// <summary>Neither the staging object nor a matching final object exists in the store (T86).</summary>
    public const string ObjectMissing = "object_missing";

    /// <summary>The upload was never completed inside the upload window; the orphan sweeper writes it.</summary>
    public const string UploadExpired = "upload_expired";

    /// <summary>
    /// The masking scan found a secret and the project's kind policy rejects such an artifact (T57(b)): the row moves
    /// <c>ready → pending_delete</c>, so it stops being evidence and the deletion job removes its object.
    /// </summary>
    public const string SecretRejected = "secret_rejected";

    /// <summary>
    /// The parse child died of its heap limit (06.3.6 AC3). The value is the one
    /// <c>ParseRunRejection.Oom</c> maps a run to, so the vocabulary word exists once for the domain and once for the
    /// mapping and a test pins the two together; the <c>artifact_parse</c> task writes it on a <c>ready</c> artifact.
    /// </summary>
    public const string ParseOom = "parse_oom";

    /// <summary>The parse child exceeded its wall clock or its CPU limit (06.3.6 AC3, <c>ParseRunRejection.Timeout</c>).</summary>
    public const string ParseTimeout = "parse_timeout";

    /// <summary>
    /// Every other failed parse — a non-zero or signal exit, output over a cap, a stdout stream that is not the child's
    /// protocol (06.3.6 AC3, <c>ParseRunRejection.Crashed</c>) — and the code a child-reported rejection record earns
    /// when its reason is not a code word (a value outside <c>^[a-z0-9_]{1,64}$</c>, D-S125-Q4): no text the parsed
    /// document influenced may reach this column (00 §5.7 S3).
    /// </summary>
    public const string ParseCrashed = "parse_crashed";
}
