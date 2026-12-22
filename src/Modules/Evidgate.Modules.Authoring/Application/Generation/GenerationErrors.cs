using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>The preflight and routing refusals of a generation request, as the shared API vocabulary spells them.</summary>
internal static class GenerationErrors
{
    /// <summary>The wire code for a deployment without a usable provider or with the kill switch off.</summary>
    internal const string HealingUnavailableCode = "healing_unavailable";

    /// <summary>The wire code for a tenant that has not approved the configured provider.</summary>
    internal const string ProviderNotApprovedCode = "healing_provider_not_approved";

    /// <summary>The wire code for an organization whose AI credit cannot cover one call.</summary>
    internal const string CreditExhaustedCode = "ai_credit_exhausted";

    /// <summary>503 <c>healing_unavailable</c>: no provider, or the kill switch is on.</summary>
    internal static Error HealingUnavailable() => new(
        HealingUnavailableCode,
        "AI processing is not available for this project right now",
        503,
        Retryable: false);

    /// <summary>403 <c>healing_provider_not_approved</c>: the tenant has no active consent for the provider.</summary>
    internal static Error ProviderNotApproved() => new(
        ProviderNotApprovedCode,
        "this tenant has not approved AI processing by the configured healing provider",
        403,
        Retryable: false);

    /// <summary>429 <c>quota_exceeded</c> with the <c>ai_credit_exhausted</c> detail the gateway answers with.</summary>
    internal static Error CreditExhausted() => new(
        ApiErrorCode.QuotaExceeded,
        "this organization has no AI credit left for a healing LLM call",
        429,
        Retryable: false,
        Details: [new ErrorDetail("healing", CreditExhaustedCode)]);

    /// <summary>503 <c>unavailable</c> with a reason: the routing configuration is missing or invalid.</summary>
    /// <param name="reason">The stable machine reason.</param>
    internal static Error Unavailable(string reason) => new(
        ApiErrorCode.Unavailable,
        "generation cannot be routed until the routing configuration is set",
        503,
        Retryable: false,
        Details: [new ErrorDetail("/routing", reason)]);

    /// <summary>The actions the contract names but this release does not serve yet.</summary>
    private static readonly string[] UnservedActions = ["test_case", "rebuild", "translate"];

    /// <summary>The refusal of the <c>action</c> member: absent, outside the closed set, or a named action not served yet.</summary>
    /// <param name="action">The requested action, or null when absent.</param>
    internal static Error? ActionError(string? action)
    {
        if (string.IsNullOrWhiteSpace(action))
        {
            return Invalid("/action", "required", "an action is required");
        }

        if (string.Equals(action, GenerationRunTask.ChecklistAction, StringComparison.Ordinal))
        {
            return null;
        }

        return UnservedActions.Contains(action, StringComparer.Ordinal)
            ? Invalid("/action", "action_not_available", "only the checklist action is served by this route")
            : Invalid("/action", "invalid", "the action is not one this route knows");
    }

    /// <summary>The refusal when the resolved profile's source is not the source the caller named.</summary>
    /// <param name="requested">The source the caller sent, or null when the route did not read one.</param>
    /// <param name="profile">The profile the id resolved to, or null when resolution failed (its own refusal wins).</param>
    internal static Error? ProfileSourceMismatch(string? requested, RoleProfilePin? profile)
    {
        if (profile is null || requested is null || string.Equals(requested, profile.Source, StringComparison.Ordinal))
        {
            return null;
        }

        return Invalid("/role_profile_ref", "profile_not_found", "no role profile with that id and source is visible in this project");
    }

    /// <summary>422 <c>request_invalid</c> with one reason at a member path.</summary>
    /// <param name="path">The offending member.</param>
    /// <param name="reason">The stable machine reason.</param>
    /// <param name="message">A secret-free summary.</param>
    internal static Error Invalid(string path, string reason, string message) =>
        AuthoringErrors.Invalid(path, reason, message);
}
