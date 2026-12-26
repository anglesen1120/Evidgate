using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.BuildingBlocks.Pipeline.Behaviours;

/// <summary>
/// The one rule for an <c>Idempotency-Key</c>, for the pipeline and for a route that keys a claim itself instead of
/// storing its response.
/// </summary>
public static class IdempotencyKeyRules
{
    /// <summary>00 §7 / the <c>idempotency_record</c> key column: a longer key is a client error, not a 22001.</summary>
    public const int MaxLength = 128;

    /// <summary>Why the key is refused, or null when it is usable.</summary>
    public static Error? Refusal(string? key) =>
        string.IsNullOrWhiteSpace(key) || key.Length > MaxLength
            // The detail path is the header's pointer in the error envelope's vocabulary, so it carries the leading
            // slash every other detail path does (`/If-Match`, `/reason`).
            ? Error.BadRequest(
                $"Idempotency-Key must be 1..{MaxLength} characters",
                [new ErrorDetail("/Idempotency-Key", string.IsNullOrWhiteSpace(key) ? "required" : "too_long")])
            : null;
}
