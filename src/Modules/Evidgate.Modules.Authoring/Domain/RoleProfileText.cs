using System.Text;
using Evidgate.BuildingBlocks.SharedKernel.Security;

namespace Evidgate.Modules.Authoring.Domain;

/// <summary>
/// The text and count rules of a role profile: the composed Unicode form, code-point limits and the closed
/// vocabulary of languages and output kinds. Normalisation and counting are <see cref="AuthoringText"/>'s.
/// </summary>
internal static class RoleProfileText
{
    /// <summary>The name cap, in code points.</summary>
    internal const int MaxNameLength = 80;

    /// <summary>The description cap, in code points.</summary>
    internal const int MaxDescriptionLength = 300;

    /// <summary>The style-instructions cap, in code points.</summary>
    internal const int MaxStyleInstructionsLength = 1500;

    /// <summary>The reason cap, in code points.</summary>
    internal const int MaxReasonLength = 500;

    /// <summary>The project cap of custom role profiles, retired ones included.</summary>
    internal const int MaxProfilesPerProject = 20;

    /// <summary>The two locales a profile may ask a generation to write in.</summary>
    internal static readonly string[] SupportedLanguages = ["vi", "en"];

    /// <summary>The output kinds a profile may be selected for.</summary>
    internal static readonly string[] SupportedOutputKinds =
        ["checklist", "test_case", "release_summary", "failure_triage"];

    /// <summary>The stored form of one text field: NFC-normalised, then trimmed at both ends.</summary>
    /// <param name="value">The caller's text, or null for an absent member.</param>
    /// <returns>The text every count and hash uses.</returns>
    internal static string Prepare(string? value) => AuthoringText.Normalize(value)?.Trim() ?? string.Empty;

    /// <summary>The length of <paramref name="value"/> in code points.</summary>
    /// <param name="value">The prepared text.</param>
    /// <returns>The number of code points.</returns>
    internal static int CountCodePoints(string? value) => AuthoringText.CodePointLength(value);

    /// <summary>
    /// True when <paramref name="text"/> is well-formed and free of control and format characters. When
    /// <paramref name="allowLineBreaks"/> is true, tab, CR and LF are allowed (not for a name).
    /// </summary>
    /// <param name="text">The prepared text.</param>
    /// <param name="allowLineBreaks">Whether <c>\n</c>, <c>\r</c> and <c>\t</c> are allowed.</param>
    internal static bool IsClean(string text, bool allowLineBreaks)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (!allowLineBreaks)
        {
            return UnicodeCleanliness.IsClean(text);
        }

        for (var index = 0; index < text.Length;)
        {
            if (!Rune.TryGetRuneAt(text, index, out var rune))
            {
                return false;
            }

            if ((Rune.IsControl(rune) || Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.Format)
                && rune.Value is not ('\n' or '\r' or '\t'))
            {
                return false;
            }

            index += rune.Utf16SequenceLength;
        }

        return true;
    }

    /// <summary>True when <paramref name="value"/> is a supported locale code.</summary>
    internal static bool IsSupportedLanguage(string value) => SupportedLanguages.Contains(value, StringComparer.Ordinal);

    /// <summary>True when <paramref name="value"/> is a supported output kind.</summary>
    internal static bool IsSupportedOutputKind(string value) => SupportedOutputKinds.Contains(value, StringComparer.Ordinal);

    /// <summary>
    /// The allowed output kinds in canonical form: ordinal-ascending, no duplicates. The caller has already refused
    /// a duplicate or an unsupported value, so this only fixes the order the hash depends on.
    /// </summary>
    internal static string[] CanonicalOutputKinds(IEnumerable<string> kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);

        return kinds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }
}
