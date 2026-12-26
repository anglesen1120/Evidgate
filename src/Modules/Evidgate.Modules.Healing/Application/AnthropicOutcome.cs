using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Serialization;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;

namespace Evidgate.Modules.Healing.Application;

/// <summary>One send's result, and how long to wait before the one permitted resend when there is one.</summary>
internal readonly record struct AnthropicAttempt(HealingLlmResult Result, TimeSpan? RetryAfter = null);

/// <summary>
/// The closed mapping from what the provider answered to the gateway's result: every status and stop reason has one
/// outcome, and one the table does not name is an error, never an answer.
/// </summary>
internal static class AnthropicOutcome
{
    private const int MaxErrorBytes = 64 * 1024;
    private const string SpendLimitCode = "enforced_spend_limit_reached";
    private const string SpendLimitMessage = "You have reached your";
    private static readonly TimeSpan OverloadedWait = TimeSpan.FromSeconds(2);

    /// <summary>The call may have been billed and nothing says what it cost: the gateway keeps its estimate.</summary>
    internal static HealingLlmResult BillingUnknown { get; } = new(HealingLlmStatuses.Error, null, 0, 0m);

    /// <summary>The deadline passed with the call in flight; its cost is unknown.</summary>
    internal static HealingLlmResult DeadlineReached { get; } = new(HealingLlmStatuses.Timeout, null, 0, 0m);

    // The provider refused before running the model, so nothing was billed.
    private static HealingLlmResult Refused { get; } = BillingUnknown with { Unbilled = true };

    // The deployment's own account cannot pay or may not call: a person must act, and no retry helps.
    private static HealingLlmResult Account { get; } = Refused with { ProviderAccount = true };

    /// <summary>The result of a streamed 200 answer.</summary>
    /// <param name="answer">What the stream said.</param>
    /// <param name="spec">The priced model the call named.</param>
    internal static HealingLlmResult Answered(AnthropicStreamAnswer answer, AiModelSpec spec)
    {
        if (!answer.Completed)
        {
            return BillingUnknown;
        }

        var (status, final) = answer.StopReason switch
        {
            "end_turn" => (HealingLlmStatuses.Ok, false),

            // Cut short or declined: the same request would be answered the same way and billed again.
            "max_tokens" or "model_context_window_exceeded" or "server_timeout" or "refusal" =>
                (HealingLlmStatuses.SchemaViolation, true),
            "schema_enforcement_failed" => (HealingLlmStatuses.SchemaViolation, false),
            _ => (HealingLlmStatuses.Error, true),
        };

        var usage = answer.Usage;
        var tokens = usage is null
            ? 0
            : (int)Math.Min(
                usage.InputTokens + usage.OutputTokens + usage.CacheReadTokens + usage.CacheWriteTokens, int.MaxValue);

        return new HealingLlmResult(
            status,
            status == HealingLlmStatuses.Ok ? answer.Text : null,
            tokens,
            usage is null ? 0m : spec.CostMicro(usage) / 1_000_000m)
        {
            Usage = usage,
            Final = final,
            StopReason = Named(answer.StopReason),
        };
    }

    // The reason is logged and the provider chose the text, so only the documented names pass through.
    private static string? Named(string? reason) => reason switch
    {
        null or "end_turn" or "max_tokens" or "model_context_window_exceeded" or "server_timeout" or "refusal"
            or "schema_enforcement_failed" or "tool_use" or "pause_turn" or "stop_sequence" => reason,
        _ => "other",
    };

    /// <summary>The result of an answer whose status is not 200.</summary>
    /// <param name="response">The response; only the error body of a 400 or a 429 is read, and none of it is kept.</param>
    /// <param name="time">The clock a <c>Retry-After</c> date is measured against.</param>
    /// <param name="cancellationToken">Cancels the read of the error body.</param>
    internal static async Task<AnthropicAttempt> RejectedAsync(
        HttpResponseMessage response, TimeProvider time, CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        switch (status)
        {
            case 401 or 402 or 403:
                return new AnthropicAttempt(Account);
            case 400 or 429:
                if (await IsAccountLimitAsync(response, cancellationToken).ConfigureAwait(false))
                {
                    return new AnthropicAttempt(Account);
                }

                return new AnthropicAttempt(Refused, status == 429 ? RetryAfter(response, time) : null);
            case 529:
                return new AnthropicAttempt(Refused, RetryAfter(response, time) ?? OverloadedWait);
            case (>= 300 and < 400) or 404 or 409 or 413:
                return new AnthropicAttempt(Refused);
            default:
                return new AnthropicAttempt(BillingUnknown);
        }
    }

    private static async Task<bool> IsAccountLimitAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var read = await BoundedHttpBody
            .ReadJsonAsync(response.Content, MaxErrorBytes, requireObject: true, cancellationToken)
            .ConfigureAwait(false);
        if (read.Status != BoundedBodyStatus.Ok)
        {
            return false;
        }

        using var body = read.Document!;

        try
        {
            var error = Member(body.RootElement, "error");
            return response.StatusCode == HttpStatusCode.TooManyRequests
                ? Text(Member(error, "details"), "error_code") == SpendLimitCode || Text(error, "error_code") == SpendLimitCode
                : Text(error, "type") == "invalid_request_error"
                    && Text(error, "message")?.StartsWith(SpendLimitMessage, StringComparison.Ordinal) == true;
        }
        catch (InvalidOperationException)
        {
            // An escape no string can hold (a lone surrogate), in a value or a member name, names no limit.
            return false;
        }
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage response, TimeProvider time)
    {
        var header = response.Headers.RetryAfter;
        var wait = header?.Delta ?? (header?.Date - time.GetUtcNow());

        return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
    }

    private static JsonElement Member(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var member) ? member : default;

    private static string? Text(JsonElement element, string name) =>
        Member(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
}
