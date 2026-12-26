using System.Text;
using System.Text.RegularExpressions;

namespace Evidgate.Modules.Ingestion.Contracts;

/// <summary>
/// The one cleaner for the untrusted error and name text a producer sends: every consumer that keeps or shows such
/// text (incident context, AI result facts) strips it here, with the same character set as <see cref="FailedLocator"/>.
/// </summary>
public static partial class UntrustedErrorText
{
    /// <summary>ANSI escape sequences (CSI, OSC and the short ESC forms) removed before any text is classified or masked.</summary>
    [GeneratedRegex(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])",
        RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Ansi();

    /// <summary>
    /// Strips ANSI sequences, control characters other than <c>\n</c> and <c>\t</c> (C0 and C1, DEL included) and
    /// bidi controls. Absent or null text is the empty string.
    /// </summary>
    public static string Clean(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        var withoutAnsi = Ansi().Replace(raw, string.Empty);
        var builder = new StringBuilder(withoutAnsi.Length);
        foreach (var c in withoutAnsi)
        {
            if (!IsStripped(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary>Cuts to at most <paramref name="maxChars"/> code points, the database's <c>char_length</c> meaning.</summary>
    public static string TruncateRunes(string text, int maxChars)
    {
        ArgumentNullException.ThrowIfNull(text);
        var builder = new StringBuilder(Math.Min(text.Length, maxChars));
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (count == maxChars)
            {
                return builder.ToString();
            }

            builder.Append(rune.ToString());
            count++;
        }

        return builder.ToString();
    }

    private static bool IsStripped(char c) => c is not ('\n' or '\t') && FailedLocator.IsForbiddenChar(c);
}
