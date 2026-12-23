using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// The closed set of reasons the gateway refuses a call before any provider is reached, and the failure each one
/// answers with. The reason travels as an <see cref="ErrorDetail"/> on a code the wire vocabulary already carries, so a
/// refusal is one stable machine token and the telemetry counter's label is the same token.
/// </summary>
internal static class HealingLlmRefusals
{
    /// <summary>No provider was selected, so the deployment places no call at all.</summary>
    internal const string ProviderDisabled = "provider_disabled";

    /// <summary>The kill switch resolves to <c>disabled</c> (or a dependency is unavailable) for the scope.</summary>
    internal const string HealingDisabled = "healing_disabled";

    /// <summary>The tenant has no active consent for this destination that covers the project, so nothing is sent.</summary>
    internal const string ProviderNotApproved = "provider_not_approved";

    /// <summary>The wire code of <see cref="ProviderNotApproved"/>: 403, and never retryable until an admin approves.</summary>
    internal const string ProviderNotApprovedCode = "healing_provider_not_approved";

    /// <summary>The project's daily budget is used up by cost or by tokens.</summary>
    internal const string BudgetExceeded = "budget_exceeded";

    /// <summary>No daily budget row exists for the project and the kind that is running must not spend unmeasured.</summary>
    internal const string BudgetNotProvisioned = "budget_not_provisioned";

    /// <summary>The budget read itself failed; the call is refused rather than placed unmeasured.</summary>
    internal const string BudgetUnreadable = "budget_unreadable";

    /// <summary>The organization's AI credit does not cover the call's reserve (or it has no credit account at all).</summary>
    internal const string AiCreditExhausted = AiCreditWriter.ExhaustedCode;

    /// <summary>The platform's daily AI spend ceiling has no room for the call's reserve.</summary>
    internal const string AiSpendCapReached = "ai_spend_cap_reached";

    /// <summary>The provider key is missing or unreadable, so no call can be placed.</summary>
    internal const string HealingUnavailable = "healing_unavailable";

    /// <summary>The installed catalog does not list the model, so it has no price and no call is placed.</summary>
    internal const string ModelNotSupported = "model_not_supported";

    /// <summary>The call id already holds a credit reserve, so the same invocation is not sent twice.</summary>
    internal const string CallIdReused = "call_id_reused";

    /// <summary>Every reason a call may be refused with, in the order the gateway checks them.</summary>
    internal static IReadOnlyList<string> Reasons { get; } =
        [
            ProviderDisabled,
            HealingDisabled,
            HealingUnavailable,
            ModelNotSupported,
            ProviderNotApproved,
            BudgetExceeded,
            BudgetNotProvisioned,
            BudgetUnreadable,
            AiCreditExhausted,
            AiSpendCapReached,
            CallIdReused,
        ];

    /// <summary>The failure of an invocation refused for <paramref name="reason"/>.</summary>
    /// <param name="reason">One of the constants of this class.</param>
    internal static Result<HealingLlmInvocation> Refuse(string reason) =>
        Result.Failure<HealingLlmInvocation>(ToError(reason));

    /// <summary>The failure a refusal carries: a code the vocabulary already has, and the reason as its only detail.</summary>
    /// <param name="reason">One of the constants of this class.</param>
    internal static Error ToError(string reason) => reason switch
    {
        // The window resets, so the same call may succeed later.
        BudgetExceeded => new Error(
            ApiErrorCode.QuotaExceeded,
            "this project has spent its healing LLM budget for today",
            429,
            Retryable: true,
            Details: Detail(reason)),

        // A deployment or a switch has to change before the call can be placed.
        ProviderDisabled => new Error(
            ApiErrorCode.Unavailable,
            "no healing LLM provider is configured for this deployment",
            503,
            Retryable: false,
            Details: Detail(reason)),

        HealingDisabled => new Error(
            ApiErrorCode.Unavailable,
            "healing is switched off for this scope",
            503,
            Retryable: false,
            Details: Detail(reason)),

        // Only an admin's consent unblocks the call, so retrying the same request changes nothing.
        ProviderNotApproved => new Error(
            ProviderNotApprovedCode,
            "this tenant has not approved AI processing by the configured healing provider",
            403,
            Retryable: false,
            Details: Detail(reason)),

        BudgetNotProvisioned => new Error(
            ApiErrorCode.Unavailable,
            "this project has no healing LLM budget provisioned",
            503,
            Retryable: false,
            Details: Detail(reason)),

        // A read fault is transient, so the same call may succeed later.
        BudgetUnreadable => new Error(
            ApiErrorCode.Unavailable,
            "the project's healing LLM budget could not be read",
            503,
            Retryable: true,
            Details: Detail(reason)),

        // Credit is bought or granted, not windowed: waiting does not help, so the call is not marked retryable.
        AiCreditExhausted => new Error(
            ApiErrorCode.QuotaExceeded,
            "this organization has no AI credit left for a healing LLM call",
            429,
            Retryable: false,
            Details: Detail(reason)),

        // The day turns, so the same call may succeed later.
        AiSpendCapReached => new Error(
            ApiErrorCode.QuotaExceeded,
            "the AI spend ceiling for today is reached",
            429,
            Retryable: true,
            Details: Detail(reason)),

        HealingUnavailable => new Error(
            ApiErrorCode.Unavailable,
            "the healing LLM provider cannot be used by this deployment right now",
            503,
            Retryable: false,
            Details: Detail(reason)),

        ModelNotSupported => new Error(
            ApiErrorCode.Unavailable,
            "this deployment does not support the requested AI model",
            503,
            Retryable: false,
            Details: Detail(reason)),

        // One call id names one invocation: a caller reusing it is refused, never sent again.
        CallIdReused => new Error(
            ApiErrorCode.IdempotencyConflict,
            "this call id already holds a credit reserve",
            409,
            Retryable: false,
            Details: Detail(reason)),

        _ => throw new ArgumentOutOfRangeException(
            nameof(reason),
            reason,
            "not a healing LLM refusal reason"),
    };

    /// <summary>The single detail every refusal carries: the subsystem and the reason token.</summary>
    /// <param name="reason">One of the constants of this class.</param>
    private static IReadOnlyList<ErrorDetail> Detail(string reason) => [new ErrorDetail("healing", reason)];
}
