using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Notifications.Delivery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Notifications.Endpoints;

/// <summary>
/// <c>POST /v1/webhooks/email-provider</c>: the Resend bounce and complaint webhook. Anonymous, no tenant, no
/// session; the route spends the per-address anonymous budget set on it by the host. The signature is checked
/// over the raw body before any parsing, one fixed refusal for every cause, and the address is only ever
/// stored as the pepper HMAC. Nothing about the address, body or signature is logged, echoed or kept.
/// </summary>
internal static class EmailProviderWebhookEndpoints
{
    /// <summary>Largest body accepted: 64 KiB, also the host's Kestrel limit for the route.</summary>
    internal const int MaxBodyBytes = 64 * 1024;

    private const string SignatureRefusal = "the webhook signature is not valid";

    /// <summary>Maps the route; the host adds the envelope filter, the body limit and the anonymous budget.</summary>
    internal static RouteHandlerBuilder MapEmailProviderWebhook(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        // The bodiless 200 replaces the response the framework would infer from the Result return type, so the
        // wrapper never reaches the served OpenAPI document.
        return routes.MapPost("/v1/webhooks/email-provider", HandleAsync)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Email provider bounce/complaint webhook (Resend, Svix-signed)");
    }

    private static async Task<Result> HandleAsync(
        HttpContext context,
        EmailSuppressions suppressions,
        IOptions<NotificationOptions> options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var key = NotificationSecretFormats.WebhookKey(options.Value.ResendWebhookSecret);
        if (key is null || !suppressions.CanHash)
        {
            return Result.Failure(new Error(
                ApiErrorCode.Unavailable, "the webhook is not configured; retry later", 503, Retryable: true));
        }

        var id = Header(context, "svix-id");
        var timestamp = Header(context, "svix-timestamp");
        var signature = Header(context, "svix-signature");

        var body = await BoundedStreamBody
            .ReadBytesAsync(context.Request.Body, MaxBodyBytes, cancellationToken, context.Request.ContentLength)
            .ConfigureAwait(false);
        if (body is null)
        {
            return Result.Failure(new Error(ApiErrorCode.PayloadTooLarge, "the webhook body is too large", 413));
        }

        if (id is null || !SvixSignature.IsValid(key, id, timestamp, signature, body, timeProvider.GetUtcNow()))
        {
            return Result.Failure(new Error(ApiErrorCode.WebhookSignatureInvalid, SignatureRefusal, 401));
        }

        var (isEvent, suppression) = Parse(body);
        if (!isEvent)
        {
            return Result.Failure(Error.Invalid("the webhook body is not a JSON event"));
        }

        if (suppression is not { } found)
        {
            // Temporary bounces, deliveries, unknown events and anything without exactly one recipient change nothing.
            return Result.Success(StatusCodes.Status204NoContent);
        }

        var outcome = await suppressions
            .RecordAsync(found.Address, found.Reason, id, SHA256.HashData(body), cancellationToken)
            .ConfigureAwait(false);

        return outcome switch
        {
            "recorded" or "duplicate" => Result.Success(StatusCodes.Status204NoContent),
            "conflict" => Result.Failure(new Error(
                ApiErrorCode.IdempotencyConflict, "this event id was already recorded with another body", 409)),
            _ => Result.Failure(new Error(
                ApiErrorCode.Unavailable, "the suppression could not be recorded; retry later", 503, Retryable: true)),
        };
    }

    private static string? Header(HttpContext context, string name) =>
        context.Request.Headers.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;

    /// <summary>False when the body is not a JSON event; no suppression for events that change nothing.</summary>
    private static (bool IsEvent, Suppression? Suppression) Parse(byte[] body)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return (false, null);
        }

        using (document)
        {
            if (UnstorableJsonText.HasUnpairedSurrogate(document.RootElement))
            {
                return (false, null);
            }

            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var typeElement)
                || typeElement.ValueKind != JsonValueKind.String)
            {
                return (false, null);
            }

            var type = typeElement.GetString();
            if (type is not ("email.bounced" or "email.complained")
                || !root.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("to", out var to)
                || to.ValueKind != JsonValueKind.Array
                || to.GetArrayLength() != 1
                || to[0].ValueKind != JsonValueKind.String)
            {
                return (true, null);
            }

            if (type == "email.bounced")
            {
                // Only a permanent bounce suppresses; a temporary one (mailbox full, deferred) still may deliver later.
                if (!data.TryGetProperty("bounce", out var bounce)
                    || bounce.ValueKind != JsonValueKind.Object
                    || !bounce.TryGetProperty("type", out var bounceType)
                    || bounceType.ValueKind != JsonValueKind.String
                    || !string.Equals(bounceType.GetString(), "Permanent", StringComparison.Ordinal))
                {
                    return (true, null);
                }
            }

            var address = to[0].GetString();
            return string.IsNullOrWhiteSpace(address)
                ? (true, null)
                : (true, new Suppression(address, type == "email.bounced" ? "bounce" : "complaint"));
        }
    }

    private readonly record struct Suppression(string Address, string Reason);
}
