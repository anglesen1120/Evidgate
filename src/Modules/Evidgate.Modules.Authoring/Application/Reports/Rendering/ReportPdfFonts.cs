using PdfSharp.Fonts;

namespace Evidgate.Modules.Authoring.Application.Reports.Rendering;

/// <summary>
/// The only fonts a PDF report can use: Public Sans Regular and Bold, embedded in the assembly (OFL-1.1). Every family
/// request maps to these faces, so no host font is ever read and a snapshot renders the same on every machine.
/// </summary>
internal static class ReportPdfFonts
{
    internal const string FamilyName = "Public Sans";
    internal const string RegularFace = "PublicSans-Regular";
    internal const string BoldFace = "PublicSans-Bold";

    private const string ResourcePrefix = "Evidgate.Modules.Authoring.Application.Reports.Rendering.Fonts.";
    private static readonly Lazy<byte[]> RegularBytes = new(() => LoadResource(RegularFace));
    private static readonly Lazy<byte[]> BoldBytes = new(() => LoadResource(BoldFace));
    private static readonly Lazy<ReportPdfFontResolver> Resolver = new(() => new ReportPdfFontResolver());

    /// <summary>Returns the embedded TrueType bytes for one of the two faces, or null for any other name.</summary>
    internal static byte[]? ReadFace(string faceName) => faceName switch
    {
        RegularFace => RegularBytes.Value,
        BoldFace => BoldBytes.Value,
        _ => null,
    };

    /// <summary>
    /// Installs the resolver as PDFsharp's global one. PDFsharp reads it once, before the first font operation, so a
    /// different resolver already in place is refused rather than silently ignored.
    /// </summary>
    internal static void EnsureRegistered()
    {
        var resolver = Resolver.Value;
        var current = GlobalFontSettings.FontResolver;
        if (current is null)
        {
            GlobalFontSettings.FontResolver = resolver;
        }
        else if (!ReferenceEquals(current, resolver))
        {
            throw new InvalidOperationException("A different PDF font resolver is already registered.");
        }
    }

    private static byte[] LoadResource(string faceName)
    {
        using var stream = typeof(ReportPdfFonts).Assembly.GetManifestResourceStream(ResourcePrefix + faceName + ".ttf")
            ?? throw new InvalidOperationException($"Embedded font {faceName} is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}

/// <summary>Resolves every family to an embedded Public Sans face; italic is simulated, bold uses the bold face.</summary>
internal sealed class ReportPdfFontResolver : IFontResolver
{
    public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic) =>
        new(isBold ? ReportPdfFonts.BoldFace : ReportPdfFonts.RegularFace, false, isItalic);

    public byte[]? GetFont(string faceName) => ReportPdfFonts.ReadFace(faceName);
}
