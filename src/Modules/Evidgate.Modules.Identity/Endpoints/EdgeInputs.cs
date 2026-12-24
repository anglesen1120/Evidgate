using System.Globalization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Identity.Endpoints;

/// <summary>
/// The 00 §9.1 inputs both endpoint classes bind at the edge: the <c>?limit=</c>
/// bound, the <c>cursor</c> parameter and the <c>Idempotency-Key</c> header. They
/// live in one place so the two route classes cannot drift into two spellings of
/// the same rule.
/// </summary>
internal static class EdgeInputs
{
    /// <summary>00 §9.1: <c>?limit=</c> defaults to 50 and is capped at 200.</summary>
    internal const int DefaultLimit = 50;

    /// <summary>00 §9.1: the largest page a client may ask for.</summary>
    internal const int MaxLimit = 200;

    /// <summary>The client's <c>Idempotency-Key</c> (00 §9.1); the C2 idempotency stage decides what a missing one means.</summary>
    internal static string IdempotencyKey(HttpContext context) =>
        context.Request.Headers["Idempotency-Key"].ToString();

    /// <summary>The longest <c>Idempotency-Key</c> a staff write stores.</summary>
    internal const int MaxKeyLength = 128;

    /// <summary>The refusal of a missing or over-long key, for a write that dedupes on it itself.</summary>
    internal static Error? IdempotencyKeyError(string key) =>
        string.IsNullOrWhiteSpace(key) || key.Length > MaxKeyLength
            ? Error.BadRequest(
                string.Create(CultureInfo.InvariantCulture, $"Idempotency-Key must be 1..{MaxKeyLength} characters"),
                [new ErrorDetail("/Idempotency-Key", string.IsNullOrWhiteSpace(key) ? "required" : "too_long")])
            : null;

    /// <summary>The raw 00 §9.1 cursor parameter, or null when absent or empty.</summary>
    internal static string? Cursor(HttpContext context)
    {
        var value = context.Request.Query["cursor"].ToString();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>
    /// Validates <c>?limit=</c> against 00 §9.1 at the edge — a binding concern, like
    /// reading a body (the skeleton slice's pattern), so an out-of-range page size
    /// never opens a transaction. Null means "valid"; the default 50 applies when the
    /// parameter is absent.
    /// </summary>
    internal static Error? LimitError(string? raw, out int limit)
    {
        limit = DefaultLimit;

        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            || parsed < 1
            || parsed > MaxLimit)
        {
            return Error.Invalid(
                string.Create(CultureInfo.InvariantCulture, $"limit must be an integer between 1 and {MaxLimit} (00 §9.1)"),
                [new ErrorDetail("limit", "out_of_range")]);
        }

        limit = parsed;
        return null;
    }

    /// <summary>
    /// Parses the optional <c>?project=</c> id: absent means none, anything but exactly one non-empty
    /// UUID (including an empty or repeated parameter) is the 422 <c>malformed</c>. Null means "valid".
    /// </summary>
    internal static Error? ProjectError(HttpContext context, out Guid? project)
    {
        project = null;
        var values = context.Request.Query["project"];

        if (values.Count == 0)
        {
            return null;
        }

        if (values.Count == 1 && Guid.TryParseExact(values[0], "D", out var parsed) && parsed != Guid.Empty)
        {
            project = parsed;
            return null;
        }

        return Error.Invalid(
            "project must be a single UUID",
            [new ErrorDetail("project", "malformed")]);
    }
}
