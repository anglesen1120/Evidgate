using Evidgate.Modules.Authoring.Application.Reports.Rendering;
using PdfSharp.Fonts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed class ReportPdfFontsTests
{
    private const string ResourcePrefix = "Evidgate.Modules.Authoring.Application.Reports.Rendering.Fonts.";
    private static readonly byte[] TrueTypeMagic = [0x00, 0x01, 0x00, 0x00];

    [Theory]
    [InlineData("PublicSans-Regular.ttf")]
    [InlineData("PublicSans-Bold.ttf")]
    [InlineData("PublicSans-OFL.txt")]
    public void EmbeddedResources_ContainEachFontAndTheLicence(string fileName) =>
        typeof(ReportPdfFonts).Assembly.GetManifestResourceNames().ShouldContain(ResourcePrefix + fileName);

    [Theory]
    [InlineData(ReportPdfFonts.RegularFace)]
    [InlineData(ReportPdfFonts.BoldFace)]
    public void ReadFace_KnownFace_ReturnsTrueTypeBytes(string face)
    {
        var bytes = ReportPdfFonts.ReadFace(face);
        bytes.ShouldNotBeNull();
        bytes[..4].ShouldBe(TrueTypeMagic);
    }

    [Theory]
    [InlineData("Arial")]
    [InlineData("../PublicSans-Regular")]
    [InlineData("PublicSans-OFL")]
    public void ReadFace_UnknownName_ReturnsNull(string face) =>
        ReportPdfFonts.ReadFace(face).ShouldBeNull();

    [Fact]
    public void Resolver_BoldRequest_MapsToBoldFaceWithoutSimulation()
    {
        var info = new ReportPdfFontResolver().ResolveTypeface("Arial", true, false);
        info.ShouldNotBeNull();
        info.FaceName.ShouldBe(ReportPdfFonts.BoldFace);
        info.MustSimulateBold.ShouldBeFalse();
        info.MustSimulateItalic.ShouldBeFalse();
    }

    [Fact]
    public void Resolver_RegularRequest_MapsToRegularFace()
    {
        var info = new ReportPdfFontResolver().ResolveTypeface("Arial", false, false);
        info.ShouldNotBeNull();
        info.FaceName.ShouldBe(ReportPdfFonts.RegularFace);
    }

    [Fact]
    public void Resolver_ItalicRequest_MapsToRegularFaceWithSimulatedItalic()
    {
        var info = new ReportPdfFontResolver().ResolveTypeface("Arial", false, true);
        info.ShouldNotBeNull();
        info.FaceName.ShouldBe(ReportPdfFonts.RegularFace);
        info.MustSimulateItalic.ShouldBeTrue();
    }

    [Fact]
    public void Resolver_GetFont_ReturnsEmbeddedBytes() =>
        new ReportPdfFontResolver().GetFont(ReportPdfFonts.RegularFace).ShouldBe(ReportPdfFonts.ReadFace(ReportPdfFonts.RegularFace));

    [Fact]
    public void EnsureRegistered_Called_InstallsGlobalResolver()
    {
        ReportPdfFonts.EnsureRegistered();
        GlobalFontSettings.FontResolver.ShouldBeOfType<ReportPdfFontResolver>();
    }
}
