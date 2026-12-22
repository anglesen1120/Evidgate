using System.Text;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Intake;
using Evidgate.Modules.Authoring.Domain;

namespace Evidgate.Modules.Authoring.Application;

/// <summary>The rule of a link-dismissal reason: NFC, trimmed, 1..500 code points, never secret-shaped.</summary>
internal static class RequirementReviewReason
{
    /// <summary>The longest accepted reason, in code points.</summary>
    internal const int MaximumCodePoints = 500;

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
        if (trimmed.Length == 0)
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

        if (!AuthoringText.Fits(trimmed, MaximumCodePoints))
        {
            return Refuse("too_long", $"the reason must be at most {MaximumCodePoints} characters");
        }

        if (IntakeText.LooksSecret(trimmed))
        {
            return Refuse("secret_value_detected", "the reason looks like a credential; remove it and send the dismissal again");
        }

        reason = trimmed;
        return null;
    }

    private static Error Refuse(string reason, string message) =>
        Error.Invalid(message, [new ErrorDetail("/reason", reason)]);
}
