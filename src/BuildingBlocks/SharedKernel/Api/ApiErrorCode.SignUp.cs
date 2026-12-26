namespace Evidgate.BuildingBlocks.SharedKernel.Api;

/// <summary>The codes of a self-service sign-up.</summary>
public static partial class ApiErrorCode
{
    /// <summary>403: new accounts are not admitted now (the platform switch is shut, no document is released, or the free plan is missing).</summary>
    public const string SignUpClosed = "sign_up_closed";

    /// <summary>409: the platform's ceiling of self-made workspaces is reached. Said the same way whether or not the address is known.</summary>
    public const string SignUpFull = "sign_up_full";

    /// <summary>422: the request did not accept both released documents (terms and privacy), or accepted none.</summary>
    public const string AcceptanceRequired = "acceptance_required";

    /// <summary>422: a document was accepted at a version, language or hash that is no longer the released one.</summary>
    public const string AcceptanceOutdated = "acceptance_outdated";

    /// <summary>403: the provider did not vouch for the address, so no account is made from it.</summary>
    public const string SignUpEmailUnverified = "sign_up_email_unverified";
}
