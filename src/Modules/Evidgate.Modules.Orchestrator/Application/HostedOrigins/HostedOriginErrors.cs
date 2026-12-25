using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Domain;

namespace Evidgate.Modules.Orchestrator.Application.HostedOrigins;

/// <summary>The refusals of the hosted-origin routes.</summary>
internal static class HostedOriginErrors
{
    /// <summary>422 <c>hosted_origin_invalid</c>: the declared origin is outside the accepted shape or host rules.</summary>
    internal static Error Invalid(string message, IReadOnlyList<ErrorDetail> details) =>
        Error.Unprocessable(ApiErrorCode.HostedOriginInvalid, message, details);

    /// <summary>422 <c>hosted_origin_invalid</c>: the origin text broke one named rule.</summary>
    internal static Error Invalid(string reason) =>
        Invalid("the hosted origin is not an acceptable https site", [new ErrorDetail("/origin", reason)]);

    /// <summary>409 <c>hosted_origin_limit</c>: the project already holds the maximum number of live origins.</summary>
    internal static Error Limit => Error.Conflict(
        ApiErrorCode.HostedOriginLimit,
        $"a project holds at most {HostedOrigin.MaxPerProject} live hosted origins");

    /// <summary>409 <c>hosted_origin_duplicate</c>: the project already declares that live origin.</summary>
    internal static Error Duplicate => Error.Conflict(
        ApiErrorCode.HostedOriginDuplicate,
        "the project already declares that live hosted origin",
        [new ErrorDetail("/origin", "duplicate")]);

    /// <summary>404: no live hosted origin with that id is visible to this project.</summary>
    internal static Error NotFound => Error.NotFound("no live hosted origin with that id is visible to this project");
}
