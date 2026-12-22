using System.Text.RegularExpressions;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// Splits a Linear description (Markdown) into its body and the criteria of its "Acceptance criteria" section. The
/// output is plain text: images are reduced to their alt text and raw HTML is dropped by <see cref="TrackerImportText"/>.
/// </summary>
internal static partial class LinearMarkdown
{
    /// <summary>The longest body kept, in code points.</summary>
    internal const int MaxBodyCodePoints = 20_000;

    /// <summary>The longest single criterion kept, in code points.</summary>
    internal const int MaxCriterionCodePoints = 2_000;

    /// <summary>The most criteria kept for one issue.</summary>
    internal const int MaxCriteria = 50;

    private const string SectionTitle = "acceptance criteria";

    /// <summary>The description without the criteria section(s) and the criteria found in them, in order.</summary>
    /// <param name="Body">Normalised body text.</param>
    /// <param name="Criteria">One entry per criterion, each normalised and non-empty.</param>
    internal sealed record Parts(string Body, IReadOnlyList<string> Criteria);

    /// <summary>Splits <paramref name="markdown"/>; null or empty gives an empty body and no criteria.</summary>
    /// <param name="markdown">The raw Linear description.</param>
    internal static Parts Split(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown))
        {
            return new Parts(string.Empty, []);
        }

        var body = new List<string>();
        var raw = new List<string>();
        var inSection = false;
        var inFence = false;
        foreach (var line in markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (FenceLine().IsMatch(line))
            {
                inFence = !inFence;
            }
            else if (!inFence && SectionHeading(line) is { } isCriteria)
            {
                inSection = isCriteria;
                if (isCriteria)
                {
                    continue;
                }
            }

            (inSection ? raw : body).Add(line);
        }

        return new Parts(Plain(string.Join('\n', body), MaxBodyCodePoints), Criteria(raw));
    }

    /// <summary>Normalises one text for storage: images become their alt text, links their label, markup is dropped, the result is capped.</summary>
    /// <param name="text">The raw text.</param>
    /// <param name="maxCodePoints">The cap in code points.</param>
    internal static string Plain(string? text, int maxCodePoints) =>
        TrackerImportText.Normalize(
            string.IsNullOrEmpty(text) ? text : Link().Replace(Image().Replace(text, "${alt}"), "${label}"),
            maxCodePoints);

    // True for the criteria heading, false for any other heading (it closes the section), null for an ordinary line.
    private static bool? SectionHeading(string line)
    {
        var title = AtxTitle(line) ?? BoldTitle(line);
        if (title is null)
        {
            return null;
        }

        title = title.Trim().TrimEnd(':').Trim();
        return string.Equals(title, SectionTitle, StringComparison.OrdinalIgnoreCase);
    }

    // The title of an ATX heading ("#" to "######"), read by hand: the markers, then the text less any closing run of
    // "#". No nested quantifiers, so a long run of spaces cannot make the match backtrack.
    private static string? AtxTitle(string line)
    {
        var i = 0;
        while (i < line.Length && i < 3 && line[i] == ' ')
        {
            i++;
        }

        var start = i;
        while (i < line.Length && line[i] == '#')
        {
            i++;
        }

        var markers = i - start;
        if (markers is 0 or > 6 || i >= line.Length || line[i] is not (' ' or '\t'))
        {
            return null;
        }

        return line[i..].Trim(' ', '\t').TrimEnd('#').TrimEnd(' ', '\t');
    }

    // The text of a line that is only bold, read after its trailing spaces and tabs are dropped.
    private static string? BoldTitle(string line)
    {
        var match = BoldLine().Match(line.TrimEnd(' ', '\t'));
        return match.Success ? match.Groups["t"].Value : null;
    }

    // Entries are normalised as they close, and reading stops once MaxCriteria non-empty entries are kept, so a long
    // section costs no builder or normalisation work for the lines it discards.
    private static List<string> Criteria(List<string> lines)
    {
        var result = new List<string>();
        var entry = new System.Text.StringBuilder();
        var open = false;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var item = ListItem().Match(line);
            if (item.Success || !open || !char.IsWhiteSpace(line[0]))
            {
                if (open && !Keep(entry, result))
                {
                    return result;
                }

                entry.Clear().Append(item.Success ? item.Groups["t"].Value.Trim() : line.Trim());
                open = true;
            }
            else
            {
                entry.Append(' ').Append(line.Trim());
            }
        }

        if (open)
        {
            Keep(entry, result);
        }

        return result;
    }

    // Adds the entry when it is non-empty once normalised; false once the cap is reached.
    private static bool Keep(System.Text.StringBuilder entry, List<string> result)
    {
        var text = Plain(entry.ToString(), MaxCriterionCodePoints);
        if (text.Length > 0)
        {
            result.Add(text);
        }

        return result.Count < MaxCriteria;
    }

    [GeneratedRegex(@"\A[ ]{0,3}(?:```|~~~)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex FenceLine();

    // A line that is only bold text acts as a heading in descriptions written without "#". The caller drops trailing
    // spaces first, so the tail is one "[ \t]*" run and an optional colon, with no second run of spaces to backtrack into.
    [GeneratedRegex(@"\A[ ]{0,3}(?:\*\*|__)(?<t>[^*_\r\n]{1,100})(?:\*\*|__)[ \t]*:?\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex BoldLine();

    [GeneratedRegex(@"\A[ \t]*(?:[-*+]|\d{1,3}[.)])[ \t]+(?:\[[ xX]\][ \t]+)?(?<t>.*)\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex ListItem();

    [GeneratedRegex(@"!\[(?<alt>[^\]\r\n]{0,200})\]\([^)\r\n]{0,2000}\)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Image();

    // A label cannot hold '[': allowing it let every bracket start a 200-char scan across a run of brackets.
    [GeneratedRegex(@"\[(?<label>[^\[\]\r\n]{0,200})\]\((?:[^()\r\n]|\([^()\r\n]*\)){0,500}\)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Link();
}
