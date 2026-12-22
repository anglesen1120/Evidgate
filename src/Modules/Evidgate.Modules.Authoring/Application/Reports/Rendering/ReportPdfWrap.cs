namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// How many characters of one font size fit across a width: <paramref name="Characters"/> by the face's average
/// advance, which decides where a line of ordinary words wraps, and <paramref name="Glyphs"/> by a full em, which
/// bounds an unbroken run so that even a run of the widest letters stays on the page.
/// </summary>
internal readonly record struct WrapWidth(int Characters, int Glyphs);

/// <summary>
/// Line breaking for the PDF layout. The layout engine never breaks inside a word, so an unbroken one would run off
/// the page; and it cannot say how tall a cell will be, so height is bounded by counting these lines.
/// </summary>
internal static class ReportPdfWrap
{
    // Average glyph advance of the embedded face, as a share of the font size, rounded up.
    private const double AverageGlyphRatio = 0.6;

    // W and M are about 0.9 em in the embedded face; a whole em per glyph leaves no run able to leave the page.
    private const double WidestGlyphRatio = 1.0;

    /// <summary>The widths for a width in points and a font size; each is at least two, so a pair never splits.</summary>
    internal static WrapWidth WidthFor(double widthPoints, double fontSize) => new(
        Math.Max(2, (int)(widthPoints / (fontSize * AverageGlyphRatio))),
        Math.Max(2, (int)(widthPoints / (fontSize * WidestGlyphRatio))));

    /// <summary>
    /// The text as lines. The author's line breaks are kept; a longer line breaks at its last space that fits, and
    /// inside a word only when the word alone is longer than one em-wide run of the line.
    /// </summary>
    internal static List<string> Lines(string text, WrapWidth width)
    {
        var lines = new List<string>();
        Walk(text, width, lines);
        return lines;
    }

    /// <summary>How many lines <see cref="Lines"/> would return, without building them.</summary>
    internal static int CountLines(string text, WrapWidth width) => Walk(text, width, null);

    // One walk serves both the list and the count, so a count can never disagree with what the layout later builds.
    private static int Walk(string text, WrapWidth width, List<string>? sink)
    {
        var count = 0;
        var from = 0;
        while (true)
        {
            var newline = text.IndexOf('\n', from);
            var lineEnd = newline < 0 ? text.Length : newline;
            count += WalkLine(text, from, lineEnd, width, sink);
            if (newline < 0)
            {
                return count;
            }

            from = newline + 1;
        }
    }

    private static int WalkLine(string text, int lineStart, int lineEnd, WrapWidth width, List<string>? sink)
    {
        var count = 0;
        var start = lineStart;
        while (NextBreak(text, start, lineEnd, width) is var (end, next) && end >= 0)
        {
            sink?.Add(text[start..end]);
            count++;
            start = next;
        }

        sink?.Add(text[start..lineEnd]);
        return count + 1;
    }

    // The end of the next line and where the line after it starts, or (-1, -1) when the rest fits as one line.
    private static (int End, int Next) NextBreak(string text, int start, int lineEnd, WrapWidth width)
    {
        var limit = Math.Min(lineEnd, start + width.Characters);
        var lastSpace = -1;
        var runStart = start;
        for (var i = start; i < limit; i++)
        {
            if (text[i] == ' ')
            {
                lastSpace = i;
                runStart = i + 1;
            }
            else if (i - runStart >= width.Glyphs)
            {
                return lastSpace > start ? (lastSpace, lastSpace + 1) : SplitWord(text, runStart + width.Glyphs);
            }
        }

        if (lineEnd - start <= width.Characters)
        {
            return (-1, -1);
        }

        if (text[limit] == ' ')
        {
            return (limit, limit + 1);
        }

        return lastSpace > start ? (lastSpace, lastSpace + 1) : SplitWord(text, limit);
    }

    // A word is cut at the character position, never between the halves of a surrogate pair.
    private static (int End, int Next) SplitWord(string text, int end)
    {
        if (char.IsHighSurrogate(text[end - 1]))
        {
            end--;
        }

        return (end, end);
    }
}
