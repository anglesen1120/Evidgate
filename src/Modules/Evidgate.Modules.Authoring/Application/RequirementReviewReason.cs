using System.Buffers;
using System.Text;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Authoring.Application.Intake;
using Evidgate.Modules.Authoring.Domain;

namespace Evidgate.Modules.Authoring.Application;

/// <summary>The rule of a link-dismissal reason: NFC, trimmed, 1..500 code points, never secret-shaped.</summary>
internal static class RequirementReviewReason
{
    // What a token is made of. Everything else, quotes and markdown marks included, ends one.
    private static readonly SearchValues<char> TokenCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/_-.");

    // Hangul fillers and the empty braille cell are letters or symbols by category, yet render blank.
    private const string BlankLooking = "\u115F\u1160\u2800\u3164\uFFA0";

    /// <summary>Normalises and judges one reason; the refusal never echoes the text.</summary>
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

        if (IntakeText.LooksSecret(trimmed) || HoldsWrappedToken(trimmed))
        {
            return Refuse("secret_value_detected", "the reason looks like a credential; remove it and send the dismissal again");
        }

        reason = trimmed;
        return null;
    }

    /// <summary>Whether anything would be seen: a letter, digit, punctuation mark or symbol that does not render blank.</summary>
    private static bool HasVisibleText(string text) => text.EnumerateRunes().Any(rune =>
        (Rune.IsLetterOrDigit(rune) || Rune.IsPunctuation(rune) || Rune.IsSymbol(rune))
        && !(rune.IsBmp && BlankLooking.Contains((char)rune.Value, StringComparison.Ordinal)));

    /// <summary>
    /// The shared word rules judge a whole word, so a token glued to any other character passes them, and a stored
    /// reason can never be deleted. This judges each run of token characters on its own.
    /// </summary>
    private static bool HoldsWrappedToken(string text)
    {
        var rest = text.AsSpan();
        for (var start = rest.IndexOfAny(TokenCharacters); start >= 0; start = rest.IndexOfAny(TokenCharacters))
        {
            rest = rest[start..];
            var end = rest.IndexOfAnyExcept(TokenCharacters);
            var run = end < 0 ? rest : rest[..end];
            rest = rest[run.Length..];
            var token = run.Trim(".-_");
            if (token.Length >= 8 && SecretShape.ValueLooksSecret(token.ToString()))
            {
                return true;
            }
        }

        return false;
    }

    private static Error Refuse(string reason, string message) =>
        Error.Invalid(message, [new ErrorDetail("/reason", reason)]);
}
