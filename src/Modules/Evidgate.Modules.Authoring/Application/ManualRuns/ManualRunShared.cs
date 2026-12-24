using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;

namespace Evidgate.Modules.Authoring.Application.ManualRuns;

/// <summary>The stored states of <c>manual_run</c>.</summary>
internal static class ManualRunStates
{
    internal const string Open = "open";

    internal const string Closed = "closed";
}

/// <summary>The refusals every manual run handler answers the same way.</summary>
internal static class ManualRunErrors
{
    /// <summary>One answer for an id that is unknown, another tenant's or another project's, so ids cannot be probed.</summary>
    internal static Error NotFound => Error.NotFound("nothing with that id is visible in this project");

    internal static Error Closed =>
        Error.Conflict(ApiErrorCode.ManualRunClosed, "the run is closed and takes no further change");

    internal static Error ReleaseNotActive =>
        Error.Unprocessable(ApiErrorCode.ReleaseNotActive, "a draft release accepts no bind; activate it first");

    /// <summary>
    /// One 422 for every file that may not be linked: unknown, another run case, project or tenant, already used,
    /// incomplete or rejected. The same answer for every cause, so no id can be probed.
    /// </summary>
    internal static Error ArtifactUnavailable =>
        AuthoringErrors.Invalid("/artifact_ids", "artifact_unavailable", "a file named in artifact_ids cannot be attached to this result");
}
