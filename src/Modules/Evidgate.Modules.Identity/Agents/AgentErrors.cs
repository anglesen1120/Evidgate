using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Identity.Agents;

/// <summary>The refusals of agent authentication.</summary>
internal static class AgentErrors
{
    /// <summary>
    /// One answer for an unknown identity, a wrong key, a malformed, expired or replayed assertion: a caller without
    /// the key learns nothing about which identities exist or what state they are in.
    /// </summary>
    public static Error Refused { get; } = new(
        ApiErrorCode.Unauthenticated,
        "the agent credential is not accepted",
        StatusCodes.Status401Unauthorized);

    /// <summary>Told only to a holder of the private key.</summary>
    public static Error Revoked { get; } = new(
        ApiErrorCode.IdentityRevoked,
        "the service identity was revoked",
        StatusCodes.Status401Unauthorized);

    /// <summary>Told only to a holder of the private key.</summary>
    public static Error Expired { get; } = new(
        ApiErrorCode.IdentityExpired,
        "the service identity has expired",
        StatusCodes.Status401Unauthorized);

    public static Error NotConfigured { get; } = new(
        ApiErrorCode.Unavailable,
        "agent identities are not configured on this deployment",
        StatusCodes.Status503ServiceUnavailable,
        Retryable: true);

    /// <summary>A live agent token presented to a route that is not open to agents.</summary>
    public static Error NoRoute { get; } = Error.Denied(
        ApiErrorCode.PermissionDenied,
        "this route is not open to an agent");
}
