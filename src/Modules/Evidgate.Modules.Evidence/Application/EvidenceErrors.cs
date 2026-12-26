using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// The 422 refusals of the artifact mint command (00 §9.2, 06.1.1 §5). Each carries its own 00 §9.2 code through
/// <see cref="Error.Unprocessable"/> — the shape a validator cannot express (the
/// <c>Error.Unprocessable</c> contract: "the domain codes a validator cannot express through
/// <c>Invalid</c>") — so the command returns them as <c>Result</c> errors (C8) and 06.1.2's
/// <c>POST /v1/artifacts/upload-url</c> surfaces them to HTTP clients. Messages never echo the client-supplied
/// value back, so a hostile key or checksum cannot travel into a log or an envelope.
/// </summary>
internal static class EvidenceErrors
{
    /// <summary>422: the command carried a client-supplied object key; keys are server-chosen only (AC1, FR-06-1).</summary>
    internal static Error ObjectKeyNotAllowed => Error.Unprocessable(
        ApiErrorCode.ObjectKeyNotAllowed,
        "the object key is chosen by the server; a client-supplied object key is not accepted",
        [new ErrorDetail("client_object_key", "not_allowed")]);

    /// <summary>422: the artifact <c>kind</c> is outside the 00 §7 closed list (06.1.1 §5).</summary>
    internal static Error KindUnknown => Error.Unprocessable(
        ApiErrorCode.KindUnknown,
        "the artifact kind is not one of the 00 §7 kinds",
        [new ErrorDetail("kind", "unknown")]);

    /// <summary>422: the declared checksum is not <c>sha256:&lt;64 lowercase hex&gt;</c> (06.1.1 §5).</summary>
    internal static Error ChecksumInvalid => Error.Unprocessable(
        ApiErrorCode.ChecksumInvalid,
        "the checksum must be sha256:<64 lowercase hex>",
        [new ErrorDetail("checksum", "invalid_format")]);

    /// <summary>422: the declared artifact size is not positive (06.1.1 §5).</summary>
    internal static Error SizeOutOfRange => Error.Unprocessable(
        ApiErrorCode.SizeOutOfRange,
        "the declared size must be greater than zero",
        [new ErrorDetail("declared_bytes", "out_of_range")]);

    /// <summary>
    /// 429 <c>quota_exceeded</c>: the project's or the organization's <c>artifact_gb_month</c> counter has no room
    /// for the declared bytes. The same envelope the ingest path answers on a quota block.
    /// </summary>
    internal static Error StorageQuotaExceeded => new(
        ApiErrorCode.QuotaExceeded,
        "the storage quota for the billing period is reached",
        StatusCodes.Status429TooManyRequests,
        Retryable: true);

    /// <summary>
    /// 403: the request carries no project scope, so no artifact can be uploaded or completed for it (00 §5.4).
    /// The route names no project, so the project comes from the credential and an org-scoped principal is
    /// refused: 06.1.2-T1 decision 10 records this refusal as <c>project_required</c>.
    /// </summary>
    internal static Error ProjectRequired => Error.Denied(
        ApiErrorCode.ProjectRequired,
        "the request is not scoped to a project, so no artifact can be uploaded or completed");

    /// <summary>
    /// 404: the run does not exist in the caller's project (06.1.2 AC6). RLS makes another tenant's run invisible,
    /// so an unknown id and a foreign id are the same answer; the handler also compares the run's project with the
    /// request scope, so a run of another project of the same org is refused too.
    /// </summary>
    internal static Error RunNotFound => Error.NotFound("the run does not exist in this project");

    /// <summary>
    /// 409, internal only (no route mints without the run scope check): the artifact's project is not the run's
    /// project. The code is local to this module and is not in the wire catalogue; a route that ever exposes the
    /// mint must add it there and answer 404 <c>RunNotFound</c> instead, so a sibling project's run id is no oracle.
    /// </summary>
    internal const string ArtifactRunProjectMismatchCode = "artifact_run_project_mismatch";

    /// <summary>The mint refusal for an artifact whose project differs from its run's project.</summary>
    internal static Error ArtifactRunProjectMismatch => Error.Conflict(
        ArtifactRunProjectMismatchCode,
        "the artifact's project is not the project of its run");

    /// <summary>
    /// 404: no stored report with that id is visible for the route's run and the caller's scope. RLS hides another
    /// tenant's row, the run predicate hides a report of another run, and the project check hides a sibling project's
    /// row, so every one of them is this single body — an unknown run included, because its reports are not visible
    /// either. No existence oracle, and no separate message per cause.
    /// </summary>
    internal static Error ReportNotFound => Error.NotFound("the report does not exist in this run");

    /// <summary>422: the cursor is not a value a report read issued, so no page position is guessed from it.</summary>
    internal static Error CursorNotIssued => Error.Invalid(
        "the cursor is not a value this endpoint issued",
        [new ErrorDetail("cursor", "malformed")]);

    /// <summary>
    /// 403: the caller has no stable credential id to bind a producer slot to (06.1.2 §5, T9/T85). A slot is
    /// bound to the credential that first wrote it, so a caller without one can never bind — it is refused before
    /// the registry is called rather than binding an empty identity.
    /// </summary>
    internal static Error NoTokenIdentity => Error.Forbidden(
        "the caller has no token identity, so no producer slot can be bound");

    /// <summary>403: an agent does not upload a raw report, whose parse reaches beyond the shard it leases.</summary>
    internal static Error ReportNotForAgents => Error.Forbidden("an agent does not upload raw reports");

    /// <summary>
    /// 422: the named <c>execution_key</c> is not a planned execution of the run (06.1.2 AC2, TL T10/T17).
    /// <c>planned_execution</c> has no <c>attempt_no</c> column, so only the key's membership is checked here;
    /// the attempt number is validated for shape (<c>&gt;= 1</c>) by the command validator.
    /// </summary>
    internal static Error UnknownExecutionKey => Error.Unprocessable(
        ApiErrorCode.UnknownExecutionKey,
        "the execution key is not a planned execution of the run",
        [new ErrorDetail("execution_key", "unknown")]);

    /// <summary>409: the project is being deleted, so a new upload is refused (06.1.2 AC6, 06.4.4 AC2).</summary>
    internal static Error ProjectDeleting => Error.Conflict(
        ApiErrorCode.ProjectDeleting,
        "the project is being deleted, so no new upload is accepted");

    /// <summary>
    /// 422: the producer upload routes capture run evidence only; the two requirement kinds are uploaded through the
    /// authoring input routes, which belong to a project and to no run.
    /// </summary>
    internal static Error InputKindNotProducible => Error.Unprocessable(
        ApiErrorCode.KindUnknown,
        "requirement artifacts are uploaded through the authoring input routes, not the producer upload route",
        [new ErrorDetail("kind", "unknown")]);

    /// <summary>
    /// 403: the authoring input routes belong to a signed-in member, who owns the uploaded artifact as
    /// <c>user:&lt;userId&gt;</c>. A caller without a user id holds no member identity to own or complete an upload.
    /// </summary>
    internal static Error MemberRequired => Error.Denied(
        ApiErrorCode.Forbidden,
        "the route requires a signed-in member");

    /// <summary>422: the declared media type is not in the kind policy's allowlist (06.1.2 AC1, 06.1.2-T3).</summary>
    internal static Error MediaTypeNotAllowed => Error.Unprocessable(
        ApiErrorCode.MediaTypeNotAllowed,
        "the media type is not accepted for this artifact kind",
        [new ErrorDetail("media_type", "not_allowed")]);

    /// <summary>
    /// 422: a declared redaction rule names a field class outside the four contract types. The value is never echoed —
    /// the refusal names the member and the reason only — and nothing is written, because an unknown type is a rule the
    /// reporter could not apply and the platform would have stored as if it had.
    /// </summary>
    internal static Error RedactionRuleTypeUnknown => Error.Unprocessable(
        ApiErrorCode.RedactionRuleTypeUnknown,
        "a redaction rule names a field class that is not one of the four contract types",
        [new ErrorDetail("redaction_rules", "rule_type_unknown")]);

    /// <summary>
    /// 422: capture of the kind is switched off for the project, or the project has no policy row for the kind and
    /// the kind has no static default (06.1.2 AC1, 06.2.2 AC2, 06.1.2-T3.1). A project row with
    /// <c>capture_enabled</c> false is this refusal however the defaults read; a kind with a static default and no
    /// row is captured with that default instead, so only the four kinds without one (the 06.1.2-T3.1 owner
    /// decision) fail closed with no row.
    /// </summary>
    internal static Error KindDisabled => Error.Unprocessable(
        ApiErrorCode.KindDisabled,
        "capture of this artifact kind is disabled for the project",
        [new ErrorDetail("kind", "disabled")]);

    /// <summary>413: the declared size is above the effective kind policy's <c>max_bytes</c> (06.1.2 AC1, 06.1.2-T3.1).</summary>
    internal static Error PayloadTooLarge => new(
        ApiErrorCode.PayloadTooLarge,
        "the declared size is above the limit for this artifact kind",
        StatusCodes.Status413PayloadTooLarge,
        Retryable: false,
        Details: [new ErrorDetail("bytes", "too_large")]);

    /// <summary>403: a generated script's file is uploaded by a signed-in member or a project API token only.</summary>
    internal static Error MemberOrTokenRequired => Error.Denied(
        ApiErrorCode.Forbidden,
        "the route requires a signed-in member or an API token");

    /// <summary>404: no such generated script in the route's project; unknown and foreign ids are one answer.</summary>
    internal static Error ScriptNotFound => Error.NotFound("the generated script does not exist in this project");

    /// <summary>409: a retired script takes no new file, refused as the other script writes refuse it.</summary>
    internal static Error ScriptRetired => Error.Conflict(
        ApiErrorCode.InvalidTransition,
        "a retired script takes no new file",
        [new ErrorDetail(string.Empty, "script_retired")]);

    /// <summary>422: a named step number is not a step of the script.</summary>
    internal static Error ScriptStepUnknown => Error.Invalid(
        "a step number is not a step of this script",
        [new ErrorDetail("step_nos", "unknown_step")]);

    /// <summary>409: the script already stores a ready file of this kind with these bytes.</summary>
    internal static Error ArtifactAlreadyStored => Error.Conflict(
        ApiErrorCode.ArtifactAlreadyStored,
        "the script already stores a file of this kind with these bytes");

    /// <summary>409: the script holds as many live files as it may.</summary>
    internal static Error ScriptFileLimit => Error.Conflict(
        ApiErrorCode.ScriptFileLimit,
        "the script already holds as many files as it may");

    /// <summary>
    /// 404: no such artifact in the caller's project (06.1.2-T2 AC6, §5). RLS makes another tenant's row
    /// invisible and the handler also compares the row's project with the request scope, so an unknown id, a
    /// foreign id and a foreign project are one answer and never an oracle.
    /// </summary>
    internal static Error ArtifactNotFound => new(
        ApiErrorCode.ArtifactNotFound,
        "the artifact does not exist in this project",
        StatusCodes.Status404NotFound);

    /// <summary>
    /// 403: the artifact is served as <c>sensitive</c> (its stored classification, the project's kind policy, or a
    /// scan that has not proved it clean) and the caller holds no <c>artifact:read_sensitive</c>. Only content is
    /// gated — the metadata route answers a masked 200 instead — and the refusal writes its own audit row before any
    /// command transaction opens, so the denial survives the rollback a failing command would cause.
    /// </summary>
    internal static Error SensitivityForbidden => Error.Denied(
        ApiErrorCode.SensitivityForbidden,
        "the artifact is sensitive, so reading its content requires artifact:read_sensitive");

    /// <summary>404: the project named by the route is unknown to this organization, or soft-deleted out of sight.</summary>
    internal static Error ProjectNotFound => Error.NotFound("the project does not exist in this organization");

    /// <summary>
    /// 409: the artifact is in a state that allows no completion (06.1.2-T2 §6) — neither the
    /// <c>pending_upload</c>/<c>uploaded</c> pair nor the replayable <c>ready</c>/<c>rejected</c> outcome, e.g.
    /// <c>pending_delete</c> or <c>deleted</c>.
    /// </summary>
    internal static Error ArtifactStateConflict => Error.Conflict(
        ApiErrorCode.ArtifactStateConflict,
        "the artifact is not awaiting an upload completion");

    /// <summary>
    /// 422: the stored report cannot be reprocessed at all — its <c>outcome</c> is <c>unsupported</c>, so no parser
    /// release ever judged it and there is none to be newer than. The refusal names the report member only: the
    /// answer must read the same for every version tried.
    /// </summary>
    internal static Error ReportUnprocessable => Error.Unprocessable(
        ApiErrorCode.RawReportUnprocessable,
        "the report was not parsed by any parser release, so it cannot be reprocessed",
        [new ErrorDetail("raw_report_id", "unprocessable")]);

    /// <summary>
    /// 422: the requested release is not one this org may parse with, or is not strictly newer than the release that
    /// judged the report. Both are one code so a client cannot tell an unregistered version from another org's
    /// project-owned one, and a version that cannot be ordered (a pre-release suffix) is refused rather than guessed
    /// at.
    /// </summary>
    internal static Error ParserVersionUnknown => Error.Unprocessable(
        ApiErrorCode.ParserVersionUnknown,
        "the parser version must be a registered release of the report's parser, newer than the one that parsed it",
        [new ErrorDetail("parser_version", "unknown")]);
}
