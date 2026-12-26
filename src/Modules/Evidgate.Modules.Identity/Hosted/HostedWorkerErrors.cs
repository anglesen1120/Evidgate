using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Identity.Hosted;

/// <summary>The refusals of hosted worker authentication.</summary>
internal static class HostedWorkerErrors
{
    /// <summary>
    /// One answer for an unknown, revoked or expired worker, a wrong key and a malformed, expired or replayed
    /// assertion: the caller learns nothing about which workers exist.
    /// </summary>
    public static Error Refused { get; } = new(
        ApiErrorCode.Unauthenticated,
        "the hosted worker credential is not accepted",
        StatusCodes.Status401Unauthorized);

    public static Error NotConfigured { get; } = new(
        ApiErrorCode.Unavailable,
        "hosted workers are not configured on this deployment",
        StatusCodes.Status503ServiceUnavailable,
        Retryable: true);

    /// <summary>A live hosted token presented to a route that is not open to its kind.</summary>
    public static Error NoRoute { get; } = Error.Denied(
        ApiErrorCode.PermissionDenied,
        "this route is not open to a hosted worker");
}
