namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// The width a run of PDF text may fill: the usable width in points, the font size and whether the face is bold.
/// Line breaking measures each unit's real advance in the embedded face, so a run is split inside a word only when
/// it could otherwise leave the cell, never on an average estimate.
/// </summary>
internal readonly record struct WrapWidth(double AvailablePoints, double FontSize, bool Bold)
{
    internal double AdvanceEm(char character) => ReportPdfText.AdvanceEm(character, Bold) * FontSize;
}

/// <summary>
/// Line breaking for the PDF layout. The layout engine never breaks inside a word, so an unbroken one would run off
/// the page; and it cannot say how tall a cell will be, so height is bounded by counting these lines.
/// </summary>
internal static class ReportPdfWrap
{
    /// <summary>The width for a width in points, a font size and a face.</summary>
    internal static WrapWidth WidthFor(double widthPoints, double fontSize, bool bold = false) =>
        new(widthPoints, fontSize, bold);

    /// <summary>
    /// The lines of the text. The author's line breaks are kept; a line breaks at its last space before its width
    /// would be exceeded, and inside a word only when the run itself is wider than the cell. A <c>[U+XXXX]</c>
    /// marker is one unit and stays whole even when it alone exceeds the cell.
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
        var used = 0.0;
        var lastSpace = -1;
        for (var i = start; i < lineEnd;)
        {
            if (text[i] == ' ')
            {
                if (used + width.AdvanceEm(' ') > width.AvailablePoints && i > start)
                {
                    return lastSpace > start ? (lastSpace, lastSpace + 1) : (i, i);
                }

                lastSpace = i;
                used += width.AdvanceEm(' ');
                i++;
                continue;
            }

            var length = UnitLength(text, i, lineEnd);
            var unitWidth = UnitWidth(text, i, length, width);
            if (used + unitWidth > width.AvailablePoints)
            {
                if (lastSpace > start)
                {
                    return (lastSpace, lastSpace + 1);
                }

                if (i > start)
                {
                    return (i, i);
                }

                // The first unit alone is wider than the cell: keep it whole on this line and break after it.
                used += unitWidth;
                i += length;
                continue;
            }

            used += unitWidth;
            i += length;
        }

        return (-1, -1);
    }

    // A "[U+XXXX]" marker is one unit (the text is prepared, so a marker is pure ASCII); any other character is one.
    private static int UnitLength(string text, int index, int lineEnd)
    {
        if (text[index] != '[' || index + 8 > lineEnd)
        {
            return 1;
        }

        if (text[index + 1] != 'U' || text[index + 2] != '+')
        {
            return 1;
        }

        var end = index + 3;
        while (end < lineEnd && end - index - 3 < 6 && Uri.IsHexDigit(text[end]))
        {
            end++;
        }

        return end - index - 3 >= 4 && end < lineEnd && text[end] == ']' ? end - index + 1 : 1;
    }

    private static double UnitWidth(string text, int index, int length, WrapWidth width)
    {
        var total = 0.0;
        for (var offset = 0; offset < length; offset++)
        {
            total += width.AdvanceEm(text[index + offset]);
        }

        return total;
    }
}
