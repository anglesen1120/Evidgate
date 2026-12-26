using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Evidgate.Modules.Identity.SignUp;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.SignUp;

/// <summary>What the shipped list may name, and which files the loader refuses.</summary>
public sealed partial class ReleasedDocumentsTests
{
    [Fact]
    public void EveryShippedEntry_IsTheBytesOfADocumentTheComplianceRegisterApproved()
    {
        var folder = Path.Combine(RepositoryRoot(), "docs", "compliance");
        var rows = Register().Matches(File.ReadAllText(Path.Combine(folder, "manifest.yaml")))
            .ToDictionary(
                match => match.Groups["file"].Value,
                match => (Version: match.Groups["version"].Value, Status: match.Groups["status"].Value),
                StringComparer.Ordinal);

        // The shipped list may be empty, so prove the register is being read at all.
        rows.Keys.ShouldContain("terms-of-service.vi.md");
        rows.Keys.ShouldContain("privacy-notice.md");

        foreach (var entry in ReleasedDocuments.LoadEmbedded().Documents)
        {
            var stem = entry.Document == ReleasedDocuments.Terms ? "terms-of-service" : "privacy-notice";
            var file = entry.Language == "vi" ? stem + ".vi.md" : stem + ".md";

            rows[file].ShouldBe((entry.Version, "approved"), file);
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, file))))
                .ShouldBe(entry.Sha256, file);
        }
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"documents":[{"document":"terms","version":"1","language":"vi","sha256":"ab"}]}""")]
    [InlineData("""{"documents":[],"extra":1}""")]
    public void AFileOfAnotherShape_StopsTheHost(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        Should.Throw<InvalidOperationException>(() => ReleasedDocuments.Parse(stream));
    }

    // %H% stands for a well-formed hash, so each file is refused for its one fault.
    [Theory]
    [InlineData("""{"document":"terms","version":"1","language":"vi","sha256":"%H%"},{"document":"terms","version":"1","language":"vi","sha256":"%H%"}""")]
    [InlineData("""{"document":"terms","version":"1","language":"vi","sha256":"%H%"},{"document":"terms","version":"2","language":"en","sha256":"%H%"}""")]
    [InlineData("""{"document":"cookies","version":"1","language":"vi","sha256":"%H%"}""")]
    [InlineData("""{"document":"terms","version":"1","language":"fr","sha256":"%H%"}""")]
    [InlineData("""{"document":"terms","version":"1 beta","language":"vi","sha256":"%H%"}""")]
    public void AListThatDoesNotNameOneCurrentVersionPerDocument_StopsTheHost(string entries)
    {
        using var stream = Listing(entries);

        Should.Throw<InvalidOperationException>(() => ReleasedDocuments.Parse(stream));
    }

    [Fact]
    public void OneVersionInBothLanguages_IsRead()
    {
        using var stream = Listing(
            """{"document":"terms","version":"1","language":"vi","sha256":"%H%"},{"document":"terms","version":"1","language":"en","sha256":"%H%"}""");

        ReleasedDocuments.Parse(stream).Documents.Count.ShouldBe(2);
    }

    private static MemoryStream Listing(string entries) =>
        new(Encoding.UTF8.GetBytes(
            "{\"documents\":[" + entries.Replace("%H%", new string('a', 64), StringComparison.Ordinal) + "]}"));

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Evidgate.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException($"Evidgate.slnx not found above '{AppContext.BaseDirectory}'");
    }

    [GeneratedRegex(
        @"- file: (?<file>\S+)\r?\n\s+version: (?<version>\S+)\r?\n\s+status: (?<status>\S+)",
        RegexOptions.CultureInvariant)]
    private static partial Regex Register();
}
