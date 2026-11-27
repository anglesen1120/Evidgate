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

    /// <summary>Normalises one text for storage: images become their alt text, markup is dropped, the result is capped.</summary>
    /// <param name="text">The raw text.</param>
    /// <param name="maxCodePoints">The cap in code points.</param>
    internal static string Plain(string? text, int maxCodePoints) =>
        TrackerImportText.Normalize(string.IsNullOrEmpty(text) ? text : Image().Replace(text, "${alt}"), maxCodePoints);

    // True for the criteria heading, false for any other heading (it closes the section), null for an ordinary line.
    private static bool? SectionHeading(string line)
    {
        var match = Heading().Match(line);
        if (!match.Success)
        {
            match = BoldLine().Match(line);
        }

        if (!match.Success)
        {
            return null;
        }

        var title = match.Groups["t"].Value.Trim().TrimEnd(':').Trim();
        return string.Equals(title, SectionTitle, StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> Criteria(List<string> lines)
    {
        var entries = new List<System.Text.StringBuilder>();
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var item = ListItem().Match(line);
            if (item.Success)
            {
                entries.Add(new System.Text.StringBuilder(item.Groups["t"].Value.Trim()));
            }
            else if (entries.Count > 0 && char.IsWhiteSpace(line[0]))
            {
                entries[^1].Append(' ').Append(line.Trim());
            }
            else
            {
                entries.Add(new System.Text.StringBuilder(line.Trim()));
            }
        }

        var result = new List<string>();
        foreach (var entry in entries)
        {
            var text = Plain(entry.ToString(), MaxCriterionCodePoints);
            if (text.Length > 0 && result.Count < MaxCriteria)
            {
                result.Add(text);
            }
        }

        return result;
    }

    [GeneratedRegex(@"\A[ ]{0,3}(?:```|~~~)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex FenceLine();

    [GeneratedRegex(@"\A[ ]{0,3}#{1,6}[ \t]+(?<t>.*?)[ \t]*#*[ \t]*\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Heading();

    // A line that is only bold text acts as a heading in descriptions written without "#".
    [GeneratedRegex(@"\A[ ]{0,3}(?:\*\*|__)(?<t>[^*_\r\n]{1,100})(?:\*\*|__)[ \t]*:?[ \t]*\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex BoldLine();

    [GeneratedRegex(@"\A[ \t]*(?:[-*+]|\d{1,3}[.)])[ \t]+(?:\[[ xX]\][ \t]+)?(?<t>.*)\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex ListItem();

    [GeneratedRegex(@"!\[(?<alt>[^\]\r\n]{0,200})\]\([^)\r\n]{0,2000}\)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Image();
}
