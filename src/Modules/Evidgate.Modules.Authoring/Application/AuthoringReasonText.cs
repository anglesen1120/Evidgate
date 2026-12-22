using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Authoring.Domain;

namespace Evidgate.Modules.Authoring.Application;

/// <summary>The rule of a reason a person writes: NFC, trimmed, 1..500 code points, never secret-shaped.</summary>
internal static class AuthoringReasonText
{
    private const string Separator = " — ";

    private const string Ellipsis = "…";

    // What wraps a token without being part of it: brackets, quotes, sentence and markdown marks.
    private static readonly char[] WrapperEdges = "{}!?*~|\"'()[]<>,;`.:".ToCharArray();

    // Hangul fillers and the empty braille cell are letters or symbols by category, yet render blank.
    private const string BlankLooking = "\u115F\u1160\u2800\u3164\uFFA0";

    /// <summary>Normalises and judges one required reason; the refusal never echoes the text.</summary>
    /// <param name="raw">The reason as sent, or null when absent.</param>
    /// <param name="reason">The NFC, trimmed reason when accepted.</param>
    internal static Error? Check(string? raw, out string reason)
    {
        reason = string.Empty;
        if (raw is null)
        {
            return Refuse("required", "the reason is required");
        }

        // NFC throws on an unpaired surrogate, so it is refused first.
        if (!RequirementRules.IsStorable(raw))
        {
            return Refuse("invalid_text", "the reason holds a NUL or an unpaired surrogate");
        }

        var trimmed = (AuthoringText.Normalize(raw) ?? string.Empty).Trim();
        if (!HasVisibleText(trimmed))
        {
            return Refuse("required", "the reason is required");
        }

        foreach (var rune in trimmed.EnumerateRunes())
        {
            if (Rune.IsControl(rune) && rune.Value is not ('\t' or '\n' or '\r'))
            {
                return Refuse("invalid_text", "the reason holds a control character");
            }
        }

        if (!AuthoringText.Fits(trimmed, RequirementRules.MaximumReasonCodePoints))
        {
            return Refuse("too_long", $"the reason must be at most {RequirementRules.MaximumReasonCodePoints} characters");
        }

        if (SecretShape.ProseLooksSecret(trimmed) || SecretShape.ProseLooksSecret(Unwrapped(trimmed)))
        {
            return Refuse("secret_value_detected", "the reason looks like a credential; remove it and send the request again");
        }

        reason = trimmed;
        return null;
    }

    /// <summary>The optional form of <see cref="Check"/>: an absent reason stays null.</summary>
    /// <param name="raw">The reason as sent, or null when absent.</param>
    /// <param name="reason">The NFC, trimmed reason, or null.</param>
    internal static Error? CheckOptional(string? raw, out string? reason)
    {
        reason = null;
        if (raw is null)
        {
            return null;
        }

        var error = Check(raw, out var checkedReason);
        if (error is null)
        {
            reason = checkedReason;
        }

        return error;
    }

    /// <summary>Reads the optional <c>reason</c> member of a request body; an explicit null is an absent one.</summary>
    /// <param name="body">The request body, possibly not an object when none was sent.</param>
    /// <param name="reason">The accepted reason, or null.</param>
    internal static Error? ReadOptional(JsonElement body, out string? reason)
    {
        reason = null;
        if (body.ValueKind != JsonValueKind.Object
            || !body.TryGetProperty("reason", out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String
            ? CheckOptional(value.GetString(), out reason)
            : Refuse("invalid_type", "reason must be a string");
    }

    /// <summary>
    /// The reason of one version row when a batch carries its own besides the row's: both, joined and held within the
    /// column's bound. The row's own reason keeps at least half the room, and so does the batch's.
    /// </summary>
    /// <param name="specific">What the action itself records for this row, or null.</param>
    /// <param name="batch">The accepted batch reason, or null.</param>
    internal static string? Compose(string? specific, string? batch)
    {
        if (specific is null || batch is null)
        {
            return specific ?? batch;
        }

        var room = RequirementRules.MaximumReasonCodePoints - Separator.Length;
        var batchRoom = Math.Max(room / 2, room - AuthoringText.CodePointLength(specific));
        var batchPart = Cut(batch, batchRoom);
        return Cut(specific, room - AuthoringText.CodePointLength(batchPart)) + Separator + batchPart;
    }

    private static string Cut(string text, int maxCodePoints)
    {
        if (AuthoringText.Fits(text, maxCodePoints))
        {
            return text;
        }

        var kept = new StringBuilder();
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (++count > maxCodePoints - Ellipsis.Length)
            {
                break;
            }

            kept.Append(rune.ToString());
        }

        return kept.Append(Ellipsis[0]).ToString();
    }

    /// <summary>Whether anything would be seen: a letter, digit, punctuation mark or symbol that does not render blank.</summary>
    private static bool HasVisibleText(string text) => text.EnumerateRunes().Any(rune =>
        (Rune.IsLetterOrDigit(rune) || Rune.IsPunctuation(rune) || Rune.IsSymbol(rune))
        && !(rune.IsBmp && BlankLooking.Contains((char)rune.Value, StringComparison.Ordinal)));

    /// <summary>
    /// The text with every word's wrapping removed, and non-ASCII marks (curly quotes, ellipsis, zero-width space)
    /// read as spaces. The shared rule trims fewer of these, and a stored reason can never be deleted. Inner ASCII
    /// punctuation stays, so a digest or a URL is still read as one word.
    /// </summary>
    private static string Unwrapped(string text)
    {
        var spaced = string.Concat(text.EnumerateRunes()
            .Select(rune => rune.IsAscii || Rune.IsLetterOrDigit(rune) ? rune.ToString() : " "));
        return string.Join(
            ' ',
            spaced.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(word => word.Trim(WrapperEdges)));
    }

    private static Error Refuse(string reason, string message) =>
        Error.Invalid(message, [new ErrorDetail("/reason", reason)]);
}
