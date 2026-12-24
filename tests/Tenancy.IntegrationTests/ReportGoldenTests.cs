using System.Text;
using System.Text.Json;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Old reports keep their bytes. The payloads were built and rendered from the code before the release report
/// existed; a stored payload must render identically, and a non-release scope must still build the stored payload.
/// </summary>
public sealed class ReportGoldenTests
{
    private const string Manifest =
        "release-en|release-vi|release-hostile-en|release-nodecision-vi|features-en|requirements-en|manualrun-vi";

    private static string Folder => Path.Combine(RepositoryPaths.RepoRoot, "tests", "Tenancy.IntegrationTests", "ReportGoldens");

    public static TheoryData<string> Cases => CaseNames();

    [Theory]
    [MemberData(nameof(Cases))]
    public void StoredPayload_RendersTheSameBytesAndNonReleasePayloadsBuildTheSameText(string name)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "manifest.json")));
        var expected = manifest.RootElement.GetProperty(name);
        var stored = File.ReadAllText(Path.Combine(Folder, name + ".json"));

        ReportGoldenSources.Sha256(Encoding.UTF8.GetBytes(stored)).ShouldBe(expected.GetProperty("payload").GetString());
        if (ReportGoldenSources.BuiltAgain.Contains(name))
        {
            ReportGoldenSources.Payload(name).ShouldBe(stored);
        }

        foreach (var format in ReportGoldenSources.Formats)
        {
            var bytes = ReportGoldenSources.Render(stored, format);
            ReportGoldenSources.RenderDigest(format, bytes).ShouldBe(expected.GetProperty(format).GetString(), $"the {format} of {name} changed");
        }
    }

    private static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in Manifest.Split('|'))
        {
            data.Add(name);
        }

        return data;
    }
}
