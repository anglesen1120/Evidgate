using System.Text.Json;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>The terminal shape of one run: state, outcome code, stage, optional error and what the call cost.</summary>
/// <param name="State">One of <c>succeeded</c>, <c>failed</c>, <c>blocked</c>.</param>
/// <param name="OutcomeCode">The row's closed outcome code.</param>
/// <param name="Stage">The progress stage the run reached: <c>generate</c> or <c>validate</c>.</param>
/// <param name="ErrorCode">The error code, or null when none is recorded.</param>
/// <param name="Retryable">Whether the recorded error says a retry may succeed.</param>
/// <param name="CostMicro">
/// The credit the call consumed as the ledger reports it, 0 when no call was placed, or null while the call is not
/// settled yet.
/// </param>
/// <param name="AiRunId">The call row id, or null when no call row exists.</param>
internal sealed record GenerationTerminal(
    string State,
    string OutcomeCode,
    string Stage,
    string? ErrorCode,
    bool Retryable,
    long? CostMicro,
    Guid? AiRunId);

/// <summary>Maps gateway refusals, statuses and call faults to the closed failure matrix of a run.</summary>
internal static class GenerationRunMapping
{
    /// <summary>The generate stage: building the envelope and placing the call.</summary>
    internal const string GenerateStage = "generate";

    /// <summary>The validate stage: parsing and writing the answer.</summary>
    internal const string ValidateStage = "validate";

    /// <summary>The refusal the gateway answers with when the organization cannot cover the reserve.</summary>
    internal const string CreditExhaustedCode = "ai_credit_exhausted";

    /// <summary>The refusal the gateway answers with when the platform's daily AI spend ceiling has no room.</summary>
    internal const string SpendCapReachedCode = "ai_spend_cap_reached";

    /// <summary>The run's model left the installed catalog before it was called.</summary>
    internal const string ModelNotSupportedCode = "ai_model_not_supported";

    // The terminals below leave cost and call id open: the run fills both from the ledger (WithCall), never from a reply.

    /// <summary>Maps a gateway refusal to its blocked or failed terminal shape.</summary>
    /// <param name="reply">The refusing reply.</param>
    internal static GenerationTerminal FromRefusal(AuthoringLlmReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return reply.Refusal switch
        {
            AuthoringLlmRefusal.CreditExhausted => new(
                "blocked", "budget_exceeded", GenerateStage, CreditExhaustedCode, false, null, null),
            AuthoringLlmRefusal.BudgetExceeded => new(
                "blocked", "budget_exceeded", GenerateStage, "budget_exceeded", true, null, null),
            AuthoringLlmRefusal.SpendCapReached => new(
                "blocked", "budget_exceeded", GenerateStage, SpendCapReachedCode, true, null, null),
            AuthoringLlmRefusal.ProviderKeyUnavailable => new(
                "blocked", "error", GenerateStage, GenerationErrors.HealingUnavailableCode, true, null, null),
            AuthoringLlmRefusal.ModelNotSupported => new(
                "blocked", "error", GenerateStage, ModelNotSupportedCode, false, null, null),
            AuthoringLlmRefusal.NotOptedIn => new(
                "blocked", "blocked_no_optin", GenerateStage, null, false, null, null),
            AuthoringLlmRefusal.KillSwitch or AuthoringLlmRefusal.ProviderDisabled => new(
                "blocked", "blocked_kill_switch", GenerateStage, GenerationErrors.HealingUnavailableCode, false,
                null, null),
            _ => new(
                "failed", "error", GenerateStage, ShortToken(reply.RefusalReason), false, null, null),
        };
    }

    /// <summary>Maps a placed call's non-ok status to its terminal shape.</summary>
    /// <param name="reply">The placed reply.</param>
    internal static GenerationTerminal FromStatus(AuthoringLlmReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return reply.Status switch
        {
            HealingLlmStatuses.Timeout => new("failed", "timeout", GenerateStage, "llm_timeout", true, null, null),
            HealingLlmStatuses.Error => new("failed", "error", GenerateStage, "llm_provider_error", true, null, null),
            HealingLlmStatuses.SchemaViolation => new(
                "failed", "llm_schema_violation", ValidateStage, "llm_schema_violation", false, null, null),
            HealingLlmStatuses.BlockedLeak => new("blocked", "blocked_leak", GenerateStage, null, false, null, null),
            HealingLlmStatuses.BlockedNoOptin => new("blocked", "blocked_no_optin", GenerateStage, null, false, null, null),
            HealingLlmStatuses.BudgetExceeded => new("blocked", "budget_exceeded", GenerateStage, null, false, null, null),
            _ => new("failed", "error", GenerateStage, ShortToken(reply.Status), false, null, null),
        };
    }

    /// <summary>A call that threw: terminal failed with a short token, retryable only for a call fault.</summary>
    /// <param name="token">The short token, never an exception message.</param>
    internal static GenerationTerminal FromFailureToken(string token) =>
        new("failed", "error", GenerateStage, token, string.Equals(token, "llm_call_failed", StringComparison.Ordinal), null, null);

    /// <summary>The blocked shape of a post-call access re-check.</summary>
    /// <param name="refusal">The access refusal.</param>
    internal static GenerationTerminal FromPostCallAccess(AuthoringLlmRefusal refusal) =>
        refusal == AuthoringLlmRefusal.NotOptedIn
            ? new GenerationTerminal("blocked", "blocked_no_optin", ValidateStage, null, false, null, null)
            : new GenerationTerminal(
                "blocked", "blocked_kill_switch", ValidateStage, GenerationErrors.HealingUnavailableCode, false, null, null);

    /// <summary>An invalid answer or a draft write that wrote nothing.</summary>
    /// <param name="code">The stable error code.</param>
    /// <param name="stage">The stage that refused.</param>
    internal static GenerationTerminal FromValidationFailure(string code, string stage) =>
        new("failed", "error", stage, code, false, null, null);

    /// <summary>The failed shape of a run that was cut short after its call may have been sent.</summary>
    internal static GenerationTerminal Interrupted() =>
        new("failed", "error", GenerateStage, "generation_interrupted", true, null, null);

    /// <summary>The succeeded shape carrying the drafts.</summary>
    internal static GenerationTerminal Succeeded() =>
        new("succeeded", "ok", ValidateStage, null, false, null, null);

    /// <summary>A run whose drafts came from a stored answer.</summary>
    internal static GenerationTerminal ServedFromCache() =>
        new("succeeded", "cache_hit", ValidateStage, null, false, null, null);

    /// <summary>
    /// Fills in what the call cost and which call row it was: the cost is null while the call is still unsettled, and
    /// the row is named only when it exists.
    /// </summary>
    /// <param name="terminal">The terminal shape.</param>
    /// <param name="call">What the ledger and call table hold for the generation's call id.</param>
    /// <param name="generationId">The generation id, which is the call id.</param>
    internal static GenerationTerminal WithCall(GenerationTerminal terminal, AuthoringLlmCallRecord call, Guid generationId)
    {
        ArgumentNullException.ThrowIfNull(terminal);
        ArgumentNullException.ThrowIfNull(call);

        return terminal with
        {
            CostMicro = call.Pending ? null : call.ConsumedMicro,
            AiRunId = call.Exists ? generationId : null,
        };
    }

    /// <summary>The error object as JSON text, or null when the terminal carries no error code.</summary>
    /// <param name="terminal">The terminal shape.</param>
    internal static string? ErrorJson(GenerationTerminal terminal)
    {
        ArgumentNullException.ThrowIfNull(terminal);

        if (terminal.ErrorCode is null)
        {
            return null;
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("code", terminal.ErrorCode);
            writer.WriteBoolean("retryable", terminal.Retryable);
            writer.WriteString("stage", terminal.Stage);
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The progress object as JSON text.</summary>
    /// <param name="stage">The reached stage.</param>
    internal static string ProgressJson(string stage) =>
        "{\"stage\":\"" + stage + "\"}";

    /// <summary>A bounded machine token, never tenant or model text.</summary>
    /// <param name="value">A gateway reason or status value.</param>
    internal static string ShortToken(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "llm_call_error";
        }

        var chars = value!.Length > 64 ? value[..64] : value;
        foreach (var character in chars)
        {
            if (!(char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.'))
            {
                return "llm_call_error";
            }
        }

        return chars;
    }
}
