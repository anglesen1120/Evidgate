using System.Text;

namespace Evidgate.BuildingBlocks.SharedKernel.Security;

public static partial class SecretShape
{
    // What wraps a token without being part of it: brackets, quotes, sentence and markdown marks.
    private static readonly char[] ReasonWrappers = "{}!?*~|\"'()[]<>,;`.:".ToCharArray();

    /// <summary>
    /// The rule for a reason a person writes into a row that can never be edited: the prose rule, applied a second
    /// time with every word's wrapping removed and non-ASCII marks (curly quotes, ellipsis, zero-width space) read
    /// as spaces. Inner ASCII punctuation stays, so a digest or a URL is still read as one word.
    /// </summary>
    /// <param name="text">The reason, normalised or not.</param>
    public static bool ReasonLooksSecret(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return ProseLooksSecret(text) || ProseLooksSecret(Unwrapped(text));
    }

    private static string Unwrapped(string text)
    {
        var spaced = string.Concat(text.EnumerateRunes()
            .Select(rune => rune.IsAscii || Rune.IsLetterOrDigit(rune) ? rune.ToString() : " "));
        return string.Join(
            ' ',
            spaced.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(word => word.Trim(ReasonWrappers)));
    }
}
