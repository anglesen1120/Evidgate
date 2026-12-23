using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;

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
}
