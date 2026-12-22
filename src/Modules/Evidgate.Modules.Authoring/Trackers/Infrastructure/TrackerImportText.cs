using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// The one cleaning rule for text that comes from a tracker: plain text only, well-formed, NFC and capped in code
/// points. The result is customer data and is never rendered as HTML.
/// </summary>
internal static partial class TrackerImportText
{
    /// <summary>Entity layers peeled when decoding exposes a tag (<c>&amp;lt;b&amp;gt;</c>); more is refused as plain text.</summary>
    private const int MaxDecodeLayers = 4;

    /// <summary>Passes of tag removal; a nested tag exposes an outer one on each pass, so the bound keeps it finite.</summary>
    private const int MaxTagPasses = 8;

    /// <summary>
    /// Returns <paramref name="text"/> with HTML tags and comments removed (also when an entity decodes to one), NUL and
    /// unpaired surrogates dropped, line ends unified, trimmed, in NFC and cut at <paramref name="maxCodePoints"/>.
    /// An input the tag scan cannot finish within its time budget yields an empty string.
    /// </summary>
    /// <param name="text">The raw provider text; null is empty.</param>
    /// <param name="maxCodePoints">The cap in Unicode code points, not UTF-16 units.</param>
    internal static string Normalize(string? text, int maxCodePoints)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxCodePoints);
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        try
        {
            var plain = StripMarkup(text);
            var composed = plain.Normalize(NormalizationForm.FormC);
            return CapCodePoints(composed.Trim(), maxCodePoints).TrimEnd();
        }
        catch (RegexMatchTimeoutException)
        {
            return string.Empty;
        }
    }

    // A decoded layer is kept only when it exposed a tag; decoding every layer would rewrite an honest "a &amp; b".
    // Layers that expose no tag are still peeled in the probe, so "&amp;lt;b&amp;gt;" reaches its tag.
    // NUL and lone surrogates go before every tag scan, so "<\0img>" cannot become "<img>" after the scan has passed.
    private static string StripMarkup(string text)
    {
        var current = RemoveTags(DropUnstorable(text));
        var probe = current;
        for (var layer = 0; layer < MaxDecodeLayers; layer++)
        {
            var decoded = DropUnstorable(WebUtility.HtmlDecode(probe));
            if (string.Equals(decoded, probe, StringComparison.Ordinal))
            {
                break;
            }

            probe = decoded;
            var stripped = RemoveTags(probe);
            if (string.Equals(stripped, probe, StringComparison.Ordinal))
            {
                continue;
            }

            current = stripped;
            probe = stripped;
        }

        return current;
    }

    // Tags nest ("<im<a>g>"): removing an inner tag exposes an outer one, so the scan repeats, bounded by MaxTagPasses.
    // A residue still shaped like an opening tag then loses its angle brackets, so no tag-shaped run survives.
    private static string RemoveTags(string text)
    {
        var current = text;
        for (var pass = 0; pass < MaxTagPasses; pass++)
        {
            var next = Tags().Replace(current, string.Empty);
            if (string.Equals(next, current, StringComparison.Ordinal))
            {
                break;
            }

            current = next;
        }

        return TagStart().IsMatch(current) ? current.Replace("<", string.Empty).Replace(">", string.Empty) : current;
    }

    private static string DropUnstorable(string text)
    {
        if (IsStorable(text))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            var c = text[index];
            if (c == '\0' || (c == '\r' && index + 1 < text.Length && text[index + 1] == '\n'))
            {
                continue;
            }

            if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                builder.Append(c).Append(text[++index]);
            }
            else if (!char.IsSurrogate(c))
            {
                builder.Append(c == '\r' ? '\n' : c);
            }
        }

        return builder.ToString();
    }

    // True when the text has no NUL, no CR and only paired surrogates, so the rewrite above would change nothing.
    private static bool IsStorable(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            var c = text[index];
            if (c is '\0' or '\r')
            {
                return false;
            }

            if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                index++;
            }
            else if (char.IsSurrogate(c))
            {
                return false;
            }
        }

        return true;
    }

    private static string CapCodePoints(string text, int maxCodePoints)
    {
        var codePoints = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (codePoints == maxCodePoints)
            {
                return text[..index];
            }

            codePoints++;
            if (char.IsHighSurrogate(text[index]))
            {
                index++;
            }
        }

        return text;
    }

    // The body excludes '<', so a run of unclosed '<' cannot make the scan quadratic.
    [GeneratedRegex(@"<[/!?A-Za-z][^<>]*>", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex Tags();

    [GeneratedRegex(@"<[/!?A-Za-z]", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex TagStart();
}
