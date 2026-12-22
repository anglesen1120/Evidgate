namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// Line breaking for the PDF layout. The layout engine never breaks inside a word, so an unbroken one would run off
/// the page; and it cannot say how tall a cell will be, so height is bounded by counting these lines.
/// </summary>
internal static class ReportPdfWrap
{
    // Average glyph advance of the embedded face, as a share of the font size, rounded up.
    private const double GlyphWidthRatio = 0.6;

    /// <summary>How many characters of a font size fit across a width in points; at least two, so a pair never splits.</summary>
    internal static int CharactersPerLine(double widthPoints, double fontSize) =>
        Math.Max(2, (int)(widthPoints / (fontSize * GlyphWidthRatio)));

    /// <summary>
    /// The text as lines of at most <paramref name="width"/> characters. The author's line breaks are kept; a longer
    /// line breaks at its last space that fits, and inside a word only when the word alone does not.
    /// </summary>
    internal static List<string> Lines(string text, int width)
    {
        var lines = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            var start = 0;
            while (line.Length - start > width)
            {
                var space = line.LastIndexOf(' ', start + width, width);
                var end = space > start ? space : start + width;
                if (end != space && char.IsHighSurrogate(line[end - 1]))
                {
                    end--;
                }

                lines.Add(line[start..end]);
                start = end == space ? end + 1 : end;
            }

            lines.Add(line[start..]);
        }

        return lines;
    }
}
