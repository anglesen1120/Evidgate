using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Authoring.Application.Reports.Rendering;
using Evidgate.Modules.Authoring.Application.Reports.Sections;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The fixed synthetic sources whose payloads and rendered bytes were captured from the code before the release
/// report existed. The same helper produced the files, so a source change here would break the comparison on purpose.
/// </summary>
internal static class ReportGoldenSources
{
    internal static readonly string[] Formats = ["xlsx", "docx", "pdf"];

    /// <summary>Case name to the payload text the code of the day built; cases in <see cref="BuiltAgain"/> are also rebuilt and compared.</summary>
    internal static IReadOnlyList<string> Names { get; } =
        ["release-en", "release-vi", "release-hostile-en", "release-nodecision-vi", "features-en", "requirements-en", "manualrun-vi"];

    /// <summary>The cases of a scope other than a release: the builders must still produce exactly the stored text for them.</summary>
    internal static IReadOnlyList<string> BuiltAgain { get; } = ["features-en", "requirements-en", "manualrun-vi"];

    internal static string Payload(string name) => name switch
    {
        "release-en" => ReportRenderFixtures.Payload("en").GetRawText(),
        "release-vi" => ReportRenderFixtures.Payload("vi").GetRawText(),
        "release-hostile-en" => ReportRenderFixtures.Payload("en", hostile: true).GetRawText(),
        "release-nodecision-vi" => ReportRenderFixtures.Payload("vi", execution: false).GetRawText(),
        "features-en" => ReportRenderFixtures.Payload(WithResults(ReportSectionFixture.Source("en"))).GetRawText(),
        "requirements-en" => ReportRenderFixtures.Payload(WithResults(ReportSectionFixture.Source("en", ReportScopeKinds.Requirements))).GetRawText(),
        "manualrun-vi" => ReportRenderFixtures.Payload(WithResults(ReportSectionFixture.Source("vi", ReportScopeKinds.ManualRun)) with { ScopeTitle = "Run <1>" }).GetRawText(),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    /// <summary>Renders a stored payload in one format and returns the file's bytes.</summary>
    internal static byte[] Render(string payloadText, string format)
    {
        using var json = JsonDocument.Parse(payloadText);
        var document = ReportDocumentMapper.Map(json.RootElement);
        using var output = new MemoryStream();
        switch (format)
        {
            case "xlsx":
                ReportXlsxRenderer.Render(document, output, CancellationToken.None);
                break;
            case "docx":
                ReportDocxRenderer.Render(document, output, CancellationToken.None);
                break;
            case "pdf":
                ReportPdfRenderer.Render(document, output, CancellationToken.None);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }

        return output.ToArray();
    }

    internal static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>
    /// The bytes that change between two renders of the same document with the PDF library: the creation and
    /// modification timestamps, the embedded font subset prefixes and the file identifiers. Nothing else may differ.
    /// </summary>
    internal static string NormalizedPdf(byte[] bytes)
    {
        var text = System.Text.Encoding.Latin1.GetString(bytes);
        text = System.Text.RegularExpressions.Regex.Replace(text, @"D:\d{14}[+-]\d{2}'\d{2}'", "D:<date>");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"20\d\d-\d\d-\d\dT\d\d:\d\d:\d\d[+-]\d\d:\d\d", "<date>");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"[A-Z]{6}\+", "SUBSET+");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"uuid:[0-9a-f-]{36}", "uuid:<id>");
        return System.Text.RegularExpressions.Regex.Replace(text, @"/ID\[<[0-9A-F]+><[0-9A-F]+>]", "/ID[<id><id>]");
    }

    /// <summary>The comparison digest of a rendered file: PDF compares its normalized bytes, the other formats their bytes.</summary>
    internal static string RenderDigest(string format, byte[] bytes) =>
        format == "pdf" ? Sha256(System.Text.Encoding.Latin1.GetBytes(NormalizedPdf(bytes))) : Sha256(bytes);

    private static ReportSource WithResults(ReportSource source) => source with
    {
        ManualResults = [new ReportManualResult(ReportSectionFixture.CurrentCase, "failed"), new ReportManualResult(ReportSectionFixture.StaleCase, "passed")],
    };
}
