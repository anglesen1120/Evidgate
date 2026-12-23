using System.Globalization;
using System.Text;

namespace Evidgate.Modules.Evidence.Application.Inputs;

/// <summary>
/// The cleaning rule of an authoring input's <c>file_name</c>: the name is stored as data only (never part of an
/// object key) and is reduced to the last path segment over both separators, with control and Unicode format
/// characters dropped, trimmed, and cut to 200 characters keeping the extension. An empty result is no name.
/// </summary>
internal static class InputFileName
{
    /// <summary>The column's bound (the migration CHECK): 1 to 200 characters.</summary>
    public const int MaxLength = 200;

    /// <summary>The request body's bound on the raw member, matching the contract schema.</summary>
    public const int MaxRequestLength = 512;

    /// <summary>The cleaned name, or null when the request carried none or nothing usable remained.</summary>
    /// <param name="raw">The raw <c>file_name</c> member of the request, if any.</param>
    public static string? Clean(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        var segmentStart = raw.LastIndexOfAny(['/', '\\']) + 1;
        var runes = new List<Rune>(raw.Length - segmentStart);
        foreach (var rune in raw.AsSpan(segmentStart).EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format)
            {
                continue;
            }

            runes.Add(rune);
        }

        runes = Trimmed(runes);
        if (runes.Count == 0)
        {
            return null;
        }

        if (runes.Count <= MaxLength)
        {
            return Text(runes);
        }

        var extension = Extension(runes);
        var stemLength = MaxLength - extension.Count;
        if (extension.Count == 0 || stemLength < 1)
        {
            return Text(runes.GetRange(0, MaxLength));
        }

        var cut = Trimmed(runes.GetRange(0, stemLength));
        cut.AddRange(extension);
        return Text(cut);
    }

    /// <summary>The extension runes (the last <c>.</c> through the end), or empty when there is none.</summary>
    private static List<Rune> Extension(List<Rune> runes)
    {
        for (var index = runes.Count - 1; index > 0; index--)
        {
            if (runes[index].Value == '.')
            {
                return index < runes.Count - 1 ? runes.GetRange(index, runes.Count - index) : [];
            }
        }

        return [];
    }

    /// <summary>The list without leading or trailing whitespace runes.</summary>
    private static List<Rune> Trimmed(List<Rune> runes)
    {
        var start = 0;
        var end = runes.Count;
        while (start < end && Rune.IsWhiteSpace(runes[start]))
        {
            start++;
        }

        while (end > start && Rune.IsWhiteSpace(runes[end - 1]))
        {
            end--;
        }

        return start == 0 && end == runes.Count ? runes : runes.GetRange(start, end - start);
    }

    /// <summary>The runes as a string.</summary>
    private static string Text(List<Rune> runes)
    {
        var builder = new StringBuilder(runes.Count);
        foreach (var rune in runes)
        {
            builder.Append(rune);
        }

        return builder.ToString();
    }
}
