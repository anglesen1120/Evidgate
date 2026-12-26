using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Microsoft.Net.Http.Headers;

namespace Evidgate.Api.OperatorIngress;

/// <summary>How the operator write routes read their precondition and their body.</summary>
internal static class OperatorRequests
{
    /// <summary>The most bytes an operator write body holds.</summary>
    internal const int MaxBodyBytes = 16 * 1024;

    private const int MaxReasonLength = 500;

    private static readonly JsonDocumentOptions BodyOptions = new() { AllowDuplicateProperties = false, MaxDepth = 4 };

    /// <summary>
    /// The content of the one strong entity tag in <c>If-Match</c>; a missing header is 428 and anything else,
    /// a wildcard included, is 400, so nothing is written over whatever happens to be there.
    /// </summary>
    internal static Error? ExpectedTag(HttpContext context, out string tag)
    {
        tag = string.Empty;
        var header = context.Request.Headers[HeaderNames.IfMatch];
        if (header.Count == 0)
        {
            return new Error(
                "precondition_required",
                "send If-Match with the ETag of the revision you read",
                StatusCodes.Status428PreconditionRequired,
                Details: [new ErrorDetail(HeaderNames.IfMatch, "required")]);
        }

        if (header.Count == 1 && header[0]!.Trim() is ['"', .. var content, '"'])
        {
            tag = content;
            return null;
        }

        return InvalidTag;
    }

    /// <summary>The refusal of an <c>If-Match</c> that is not a tag this surface issued.</summary>
    internal static Error InvalidTag { get; } = Error.BadRequest(
        "If-Match must be the ETag of one revision", [new ErrorDetail(HeaderNames.IfMatch, "invalid")]);

    /// <summary>
    /// The JSON body, or null when there is none to use. It is read by the handler rather than bound, so nothing of
    /// an unauthenticated caller's body is ever parsed.
    /// </summary>
    internal static async Task<JsonElement?> BodyAsync(HttpContext context)
    {
        if (!context.Request.HasJsonContentType())
        {
            return null;
        }

        try
        {
            using var body = await JsonDocument
                .ParseAsync(context.Request.Body, BodyOptions, context.RequestAborted)
                .ConfigureAwait(false);
            return UnstorableJsonText.HasUnpairedSurrogate(body.RootElement) ? null : body.RootElement.Clone();
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // The parser's message can quote the body, so it is not passed on. The second type is a member name it
            // cannot transcode while looking for duplicates.
            return null;
        }
    }

    /// <summary>
    /// The reason an audited command records: 1–500 characters after trimming, with no control or format
    /// characters; null for anything else.
    /// </summary>
    internal static string? ReasonOf(JsonElement property)
    {
        if (property.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var reason = property.GetString()!.Trim();
        return reason.Length > 0 && reason.EnumerateRunes().Count() <= MaxReasonLength
            && UnicodeCleanliness.IsClean(reason)
                ? reason
                : null;
    }

    /// <summary>The 400 answer for a body that is not the expected JSON object.</summary>
    internal static Error InvalidBody(string message) =>
        Error.BadRequest(message, [new ErrorDetail("body", "invalid_json")]);
}
