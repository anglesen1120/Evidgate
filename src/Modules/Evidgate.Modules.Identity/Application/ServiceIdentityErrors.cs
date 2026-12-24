using System.Globalization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Identity.Application;

/// <summary>The refusals of the service-identity management routes.</summary>
internal static class ServiceIdentityErrors
{
    /// <summary>The most identities of one organization that may be active at once.</summary>
    internal const int MaxActivePerOrg = 200;

    /// <summary>503: no signing key, so an identity could never exchange for a token.</summary>
    public static Error NotConfigured { get; } = new(
        ApiErrorCode.Unavailable,
        "agent identities are not configured on this deployment",
        StatusCodes.Status503ServiceUnavailable,
        Retryable: true);

    /// <summary>403: there is no membership row to record as the creator.</summary>
    public static Error NoMembership { get; } = Error.Denied(
        ApiErrorCode.NoMembership,
        "service identities are created by an active member of the organization");

    public static Error PoolNotFound { get; } =
        Error.NotFound("no agent pool with that id is visible to this tenant");

    public static Error NotFound { get; } =
        Error.NotFound("no service identity with that id is visible to this tenant");

    public static Error TooMany { get; } = Error.Invalid(
        string.Create(CultureInfo.InvariantCulture, $"an organization holds at most {MaxActivePerOrg} active service identities"),
        [new ErrorDetail("name", "too_many_identities")]);

    /// <summary>422: <c>expires_at</c> is in the past or beyond the maximum lifetime.</summary>
    public static Error Expiry(string reason, string message) =>
        Error.Unprocessable(ApiErrorCode.RequestInvalid, message, [new ErrorDetail("expires_at", reason)]);
}
