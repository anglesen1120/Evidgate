using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Login;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Identity.SignUp;

/// <summary>The refusals of a sign-up. None says whether an address is known.</summary>
internal static class SignUpErrors
{
    public static Error Closed { get; } = new(
        ApiErrorCode.SignUpClosed,
        "new accounts are not open right now",
        StatusCodes.Status403Forbidden);

    public static Error Full { get; } = Error.Conflict(
        ApiErrorCode.SignUpFull,
        "no more new workspaces can be made right now; try again later");

    public static Error AcceptanceRequired { get; } = Error.Unprocessable(
        ApiErrorCode.AcceptanceRequired,
        "both the terms of service and the privacy notice must be accepted");

    public static Error AcceptanceOutdated { get; } = Error.Unprocessable(
        ApiErrorCode.AcceptanceOutdated,
        "the accepted terms or privacy notice is not the current one; read the current version and accept it");

    public static Error EmailUnverified { get; } = new(
        ApiErrorCode.SignUpEmailUnverified,
        "the provider did not confirm this address, so no account can be made from it",
        StatusCodes.Status403Forbidden);

    /// <summary>Counts a refused attempt under the counter's closed vocabulary and returns the refusal.</summary>
    public static Error Count(Error refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);

        EvidgateTelemetry.RecordSignUp(refusal.Code switch
        {
            ApiErrorCode.SignUpEmailUnverified => "email_unverified",
            ApiErrorCode.SignUpClosed => "closed",
            ApiErrorCode.SignUpFull => "full",
            _ => refusal.Code,
        });

        return refusal;
    }
}
