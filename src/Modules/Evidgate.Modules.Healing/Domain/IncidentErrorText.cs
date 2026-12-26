using System.Text;

namespace Evidgate.Modules.Healing.Domain;

/// <summary>First-line extraction and size caps for the untrusted error and locator text an incident keeps.</summary>
internal static class IncidentErrorText
{
    internal const int MaxErrorTextBytes = 8192;
    internal const int MaxLocatorValueChars = 512;
    internal const int MaxLocatorNameChars = 256;

    /// <summary>The first line of cleaned text, trimmed; the classifier reads no further.</summary>
    internal static string FirstLine(string cleaned)
    {
        ArgumentNullException.ThrowIfNull(cleaned);
        var end = cleaned.IndexOf('\n');
        return (end < 0 ? cleaned : cleaned[..end]).Trim();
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
}
