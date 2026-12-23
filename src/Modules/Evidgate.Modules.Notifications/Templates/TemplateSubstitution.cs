using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;

namespace Evidgate.Modules.Notifications.Templates;

/// <summary>
/// Fills <c>{name}</c> placeholders in one pass: a substituted value is appended and never scanned again, so a value
/// that itself reads <c>{link}</c> stays literal text.
/// </summary>
internal static class TemplateSubstitution
{
    /// <summary>The longest a value may be in a mail; the database bounds the stored parameters more tightly.</summary>
    internal const int MaxValueLength = 200;

    // Vietnamese and the Latin ranges stay readable in the markup; markup characters are always encoded.
    private static readonly HtmlEncoder Markup = HtmlEncoder.Create(
        UnicodeRanges.BasicLatin,
        UnicodeRanges.Latin1Supplement,
        UnicodeRanges.LatinExtendedA,
        UnicodeRanges.LatinExtendedB,
        UnicodeRanges.LatinExtendedAdditional,
        UnicodeRanges.CombiningDiacriticalMarks);

    /// <summary>The distinct placeholder names of a pattern, in order of first use.</summary>
    /// <exception cref="FormatException">A brace that does not open or close a well-formed placeholder.</exception>
    internal static IReadOnlyList<string> PlaceholdersIn(string pattern)
    {
        var names = new List<string>();
        foreach (var (isPlaceholder, text) in Tokenize(pattern))
        {
            if (isPlaceholder && !names.Contains(text))
            {
                names.Add(text);
            }
        }

        return names;
    }

    /// <summary>Replaces each placeholder by its entry in <paramref name="values"/>.</summary>
    /// <exception cref="FormatException">The pattern is malformed or names a placeholder with no value.</exception>
    internal static string Apply(string pattern, IReadOnlyDictionary<string, string> values)
    {
        var result = new StringBuilder(pattern.Length + 64);
        foreach (var (isPlaceholder, text) in Tokenize(pattern))
        {
            if (!isPlaceholder)
            {
                result.Append(text);
            }
            else if (values.TryGetValue(text, out var value))
            {
                result.Append(value);
            }
            else
            {
                throw new FormatException($"the template names the unknown placeholder '{text}'");
            }
        }

        return result.ToString();
    }

    /// <summary>A value as one line of plain text: control and line-separator characters removed, bounded in length.</summary>
    internal static string Clean(string value)
    {
        var result = new StringBuilder(Math.Min(value.Length, MaxValueLength));
        Span<char> buffer = stackalloc char[2];
        foreach (var rune in value.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (Rune.IsControl(rune)
                || category is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Format)
            {
                continue;
            }

            if (result.Length + rune.Utf16SequenceLength > MaxValueLength)
            {
                break;
            }

            result.Append(buffer[..rune.EncodeToUtf16(buffer)]);
        }

        return result.ToString().Trim();
    }

    /// <summary>A cleaned value as HTML text or as a quoted attribute value.</summary>
    internal static string EncodeMarkup(string cleaned) => Markup.Encode(cleaned);

    private static IEnumerable<(bool IsPlaceholder, string Text)> Tokenize(string pattern)
    {
        var position = 0;
        while (position < pattern.Length)
        {
            var brace = pattern.AsSpan(position).IndexOfAny('{', '}');
            if (brace < 0)
            {
                yield return (false, pattern[position..]);
                yield break;
            }

            brace += position;
            if (pattern[brace] == '}')
            {
                throw new FormatException("the template holds a closing brace with no placeholder");
            }

            if (brace > position)
            {
                yield return (false, pattern[position..brace]);
            }

            var close = pattern.IndexOf('}', brace + 1);
            var name = close < 0 ? string.Empty : pattern[(brace + 1)..close];
            if (!IsName(name))
            {
                throw new FormatException("the template holds a malformed placeholder");
            }

            yield return (true, name);
            position = close + 1;
        }
    }

    private static bool IsName(string name)
    {
        if (name.Length == 0 || name[0] is < 'a' or > 'z')
        {
            return false;
        }

        foreach (var character in name)
        {
            if (character is not ((>= 'a' and <= 'z') or '_'))
            {
                return false;
            }
        }

        return true;
    }
}
