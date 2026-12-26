using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Healing.Application;

/// <summary>The answers of the AI consent routes; module-local codes, like the support-grant errors.</summary>
internal static class HealingOptInErrors
{
    /// <summary>422: the request parses but names something the consent cannot hold.</summary>
    /// <param name="path">The member at fault.</param>
    /// <param name="reason">The reason token.</param>
    /// <param name="message">What was wrong.</param>
    internal static Error Invalid(string path, string reason, string message) =>
        Error.Unprocessable("optin_invalid", message, [new ErrorDetail(path, reason)]);

    /// <summary>403: the requester and the approver must be two different people.</summary>
    internal static Error ApproverMustDiffer { get; } =
        Error.Denied("approver_must_differ", "the person who requested the consent cannot approve it");

    /// <summary>400: the sole-member flag claims something false when the approver is not the requester.</summary>
    internal static Error SoleFlagNotApplicable { get; } = Error.BadRequest(
        "sole_member_acknowledged applies only to a member approving their own request",
        [new ErrorDetail("sole_member_acknowledged", "not_applicable")]);

    /// <summary>409: a requested or active consent already holds the provider.</summary>
    internal static Error AlreadyRequested { get; } = Error.Conflict(
        "optin_already_requested",
        "a consent for this provider is already requested or active");

    /// <summary>409: the consent is not an unexpired request.</summary>
    internal static Error NotRequested { get; } =
        Error.Conflict("optin_not_requested", "the consent is not an unexpired request");

    /// <summary>409: the consent is not active.</summary>
    internal static Error NotActive { get; } = Error.Conflict("optin_not_active", "the consent is not active");

    /// <summary>404: no consent of the caller's tenant has that id.</summary>
    internal static Error NotFound { get; } = Error.NotFound("no consent with that id is visible to this tenant");

    /// <summary>404: the <c>{o}</c> of the path is not the tenant the request runs as.</summary>
    internal static Error OrgNotVisible { get; } =
        Error.NotFound("no organization with that id is visible to this tenant");

    /// <summary>403: only a signed-in member decides on a consent.</summary>
    internal static Error MembersOnly { get; } =
        Error.Forbidden("consent to an AI provider is given by a member, never by an agent, CI or service identity");
}
