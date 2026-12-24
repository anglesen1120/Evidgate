using System.Text;
using System.Text.RegularExpressions;

using Evidgate.Modules.Ingestion.Contracts;

namespace Evidgate.Modules.Healing.Domain;

/// <summary>Cleaning, first-line extraction and size caps for the untrusted error and locator text an incident keeps.</summary>
internal static partial class IncidentErrorText
{
    internal const int MaxErrorTextBytes = 8192;
    internal const int MaxLocatorValueChars = 512;
    internal const int MaxLocatorNameChars = 256;

    /// <summary>ANSI escape sequences (CSI, OSC and the short ESC forms) removed before any text is classified or masked.</summary>
    [GeneratedRegex(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])",
        RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Ansi();

    /// <summary>
    /// Strips ANSI sequences, control characters other than <c>\n</c> and <c>\t</c> (C0 and C1, DEL included) and
    /// bidi controls. Absent or null text is the empty string.
    /// </summary>
    internal static string Clean(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        var withoutAnsi = Ansi().Replace(raw, string.Empty);
        var builder = new StringBuilder(withoutAnsi.Length);
        foreach (var c in withoutAnsi)
        {
            if (IsStripped(c))
            {
                continue;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>The first line of cleaned text, trimmed; the classifier reads no further.</summary>
    internal static string FirstLine(string cleaned)
    {
        ArgumentNullException.ThrowIfNull(cleaned);
        var end = cleaned.IndexOf('\n');
        return (end < 0 ? cleaned : cleaned[..end]).Trim();
    }

    /// <summary>Cuts to at most <paramref name="maxChars"/> code points, the database's <c>char_length</c> meaning.</summary>
    internal static string TruncateRunes(string text, int maxChars)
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

    /// <summary>Cuts to at most <paramref name="maxBytes"/> UTF-8 bytes on a rune boundary.</summary>
    internal static string TruncateUtf8(string text, int maxBytes, out bool truncated)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
        {
            truncated = false;
            return text;
        }

        truncated = true;
        var builder = new StringBuilder(Math.Min(text.Length, maxBytes));
        var used = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var length = rune.Utf8SequenceLength;
            if (used + length > maxBytes)
            {
                break;
            }

            builder.Append(rune.ToString());
            used += length;
        }

        return builder.ToString();
    }

    private static bool IsStripped(char c) => c is not ('\n' or '\t') && FailedLocator.IsForbiddenChar(c);
}
