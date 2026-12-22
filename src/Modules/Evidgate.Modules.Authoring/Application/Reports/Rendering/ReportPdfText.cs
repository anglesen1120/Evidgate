using System.Globalization;
using System.Text;
using Evidgate.Modules.Authoring.Domain;
using PdfSharp.Drawing;
using PdfSharp.Fonts;

namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// Prepares every PDF text: strips what XML and PDF text cannot carry, composes the text to NFC, and replaces each
/// code point the embedded faces cannot draw with a visible <c>[U+XXXX]</c> marker, so no character disappears.
/// Coverage comes from the embedded font's cmap through PDFsharp's glyph lookup, not from a hand-kept table.
/// </summary>
internal static class ReportPdfText
{
    internal const string EnglishMarkerNotice =
        "Characters outside the PDF font are shown as [U+XXXX] code points.";

    internal const string VietnameseMarkerNotice =
        "Các ký tự ngoài phông chữ PDF được hiển thị dưới dạng mã điểm [U+XXXX].";

    private static readonly Lazy<XFont> Regular = new(() => new XFont(ReportPdfFonts.FamilyName, 10, XFontStyleEx.Regular));
    private static readonly Lazy<XFont> Bold = new(() => new XFont(ReportPdfFonts.FamilyName, 10, XFontStyleEx.Bold));

    // One coverage row per UTF-16 plane, filled on first use: a plane scan is ~65k glyph lookups.
    private static readonly bool[]?[] Planes = new bool[]?[17];
    private static readonly object PlaneLock = new();

    /// <summary>The one explanatory line a report carries when any marker was used, in the report's own language.</summary>
    internal static string MarkerNotice(string language) =>
        string.Equals(language, "vi", StringComparison.Ordinal) ? VietnameseMarkerNotice : EnglishMarkerNotice;

    /// <summary>
    /// The drawable text: cleaned, composed to NFC, and with every code point neither face can draw written as
    /// <c>[U+XXXX]</c> (an astral code point is one marker, at least four hex digits). Markers are pure ASCII, so
    /// preparing an already prepared text changes nothing.
    /// </summary>
    internal static string Prepare(string text, out bool usedMarker)
    {
        usedMarker = false;
        var composed = Compose(Clean(text));
        StringBuilder? builder = null;
        for (var index = 0; index < composed.Length;)
        {
            var character = composed[index];
            if (character == '\n')
            {
                builder?.Append(character);
                index++;
                continue;
            }

            var length = char.IsHighSurrogate(character) && index + 1 < composed.Length && char.IsLowSurrogate(composed[index + 1])
                ? 2
                : 1;
            var codePoint = length == 2 ? char.ConvertToUtf32(character, composed[index + 1]) : character;
            if (IsDrawable(codePoint))
            {
                builder?.Append(composed, index, length);
            }
            else
            {
                if (builder is null)
                {
                    builder = new StringBuilder(composed.Length + 16);
                    builder.Append(composed, 0, index);
                }

                builder.Append(string.Create(CultureInfo.InvariantCulture, $"[U+{codePoint:X4}]"));
                usedMarker = true;
            }

            index += length;
        }

        return builder?.ToString() ?? composed;
    }

    /// <summary>Strips characters XML and PDF text cannot carry; keeps line feeds and all valid text.</summary>
    private static string Clean(string text)
    {
        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var character = text[i];
            if (char.IsHighSurrogate(character) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                builder.Append(character).Append(text[++i]);
            }
            else if (char.IsSurrogate(character) || character is '\uFFFE' or '\uFFFF')
            {
                builder.Append('\uFFFD');
            }
            else if (character == '\r')
            {
                continue;
            }
            else
            {
                builder.Append(character == '\n' || character >= ' ' ? character : ' ');
            }
        }

        return builder.ToString();
    }

    // Stored text is NFC, but a snapshot can carry decomposed text; composing first means a decomposed Vietnamese
    // letter finds its precomposed glyph instead of an uncovered combining mark. Noncharacters outside the BMP are
    // not composable and are left as they are, so the coverage check marks them.
    private static string Compose(string text)
    {
        if (text.Length == 0)
        {
            return text;
        }

        try
        {
            return AuthoringText.Normalize(text) ?? text;
        }
        catch (ArgumentException)
        {
            return text;
        }
    }

    private static bool IsDrawable(int codePoint)
    {
        var plane = codePoint >> 16;
        var coverage = Planes[plane];
        if (coverage is null)
        {
            lock (PlaneLock)
            {
                coverage = Planes[plane];
                if (coverage is null)
                {
                    coverage = BuildPlane(plane);
                    Planes[plane] = coverage;
                }
            }
        }

        return coverage[codePoint & 0xFFFF];
    }

    // Both faces are used (regular body, bold headings), so a code point is drawable only when both carry it.
    private static bool[] BuildPlane(int plane)
    {
        ReportPdfFonts.EnsureRegistered();
        var regular = Regular.Value;
        var bold = Bold.Value;
        var coverage = new bool[0x10000];
        for (var unit = 0; unit < coverage.Length; unit++)
        {
            var codePoint = (plane << 16) + unit;
            if (codePoint is >= 0xD800 and <= 0xDFFF)
            {
                continue;
            }

            coverage[unit] = GlyphHelper.GlyphIndexFromCodePoint(codePoint, regular) != 0
                && GlyphHelper.GlyphIndexFromCodePoint(codePoint, bold) != 0;
        }

        return coverage;
    }
}
