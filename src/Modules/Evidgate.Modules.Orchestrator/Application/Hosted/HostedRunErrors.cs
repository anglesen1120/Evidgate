using System.Globalization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Orchestrator.Application.Hosted;

/// <summary>The refusals of a hosted run request; none carries a URL, a digest or script text.</summary>
internal static class HostedRunErrors
{
    /// <summary>409: this deployment does not take hosted runs.</summary>
    internal static Error AdmissionDisabled => Error.Conflict(
        "hosted_admission_disabled",
        "hosted runs are not enabled on this deployment");

    /// <summary>409: the operator has configured no runner image.</summary>
    internal static Error ImageMissing => Error.Conflict(
        "hosted_runner_image_missing",
        "no runner image is configured on this deployment");

    /// <summary>422: no approved revision of this project has that id, whether or not it exists elsewhere.</summary>
    internal static Error RevisionNotApproved => Error.Unprocessable(
        ScriptPinFault.NotApproved,
        "no approved script revision of this project has that id",
        [new ErrorDetail("/script_revision_id", ScriptPinFault.NotApproved)]);

    /// <summary>422: the revision has another content hash than the request named.</summary>
    internal static Error RevisionHashMismatch => Error.Unprocessable(
        ScriptPinFault.HashMismatch,
        "the script revision has a different content hash",
        [new ErrorDetail("/content_hash", ScriptPinFault.HashMismatch)]);

    /// <summary>422: the script was retired.</summary>
    internal static Error RevisionRetired => Error.Unprocessable(
        "script_revision_retired",
        "the script of this revision is retired",
        [new ErrorDetail("/script_revision_id", "script_revision_retired")]);

    /// <summary>422: a revision without a catalogue case has nothing a run could report on.</summary>
    internal static Error RevisionWithoutCase => Error.Unprocessable(
        "hosted_script_case_missing",
        "the script revision is not linked to a test case",
        [new ErrorDetail("/script_revision_id", "hosted_script_case_missing")]);

    /// <summary>422: no live origin of this project has that id.</summary>
    internal static Error OriginUnknown => Error.Unprocessable(
        "hosted_origin_unknown",
        "no declared origin of this project has that id",
        [new ErrorDetail("/origin_id", "hosted_origin_unknown")]);

    /// <summary>422: the manifest plans something else than the one script would execute.</summary>
    internal static Error PlanMismatch => Error.Unprocessable(
        "hosted_plan_mismatch",
        "the manifest must plan exactly one execution of the script's test case (one variant, one target) in one shard",
        [new ErrorDetail("/manifest_id", "hosted_plan_mismatch")]);

    /// <summary>422: no sha256 digest exists among the components.</summary>
    internal static Error BuildRequired => Error.Unprocessable(
        "hosted_run_build_required",
        "a hosted run requires one sha256 build digest among its components",
        [new ErrorDetail("/components", "required")]);

    /// <summary>422: more than one distinct sha256 digest, so none is chosen.</summary>
    internal static Error BuildAmbiguous(int distinct) => Error.Unprocessable(
        "hosted_run_build_ambiguous",
        string.Create(
            CultureInfo.InvariantCulture,
            $"the run's components carry {distinct} distinct sha256 build digests; exactly one is required"),
        [new ErrorDetail("/components", "ambiguous")]);

    /// <summary>422: a rerun would copy the run without its request, script pin and job; a new request makes one.</summary>
    internal static Error RerunUnsupported => Error.Unprocessable(
        "hosted_run_rerun_unsupported",
        "a hosted run is not rerun; request a new hosted run");

    /// <summary>422: the run would stop collecting before the job may stop executing.</summary>
    internal static Error TimeoutTooLong => Error.Unprocessable(
        "hosted_run_timeout_too_long",
        "the project's collection timeout is shorter than a hosted run may execute");
}
