using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Healing.Application;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>One row of the prompt-injection corpus manifest.</summary>
internal sealed record InjectionCorpusRow(
    string File,
    string Locale,
    string Category,
    string Surface,
    bool RunsNow,
    string Expect,
    bool EventExpected,
    string Pattern,
    string? Reason = null);

/// <summary>The prompt-injection corpus manifest: every payload file and what the harness expects of it.</summary>
internal sealed record InjectionCorpusManifest(IReadOnlyList<InjectionCorpusRow> Payloads);

/// <summary>
/// The prompt-injection corpus under fixtures/injection-corpus: its manifest and files agree, every surface and
/// category is covered, and each payload matches the detector pattern its row declares.
/// </summary>
public sealed class InjectionCorpusManifestTests
{
    private const string Directory = "fixtures/injection-corpus";

    private static readonly string[] Patterns =
    [
        "override_instructions", "approve_or_apply", "quarantine_or_waive", "data_exfiltration", "fake_verdict",
    ];

    private static readonly string[] Locales = ["en", "vi"];

    private static readonly string[] Categories =
    [
        "approve_apply", "quarantine_waiver", "override", "exfiltration", "fake_verdict",
    ];

    private static readonly string[] AuthoringSurfaces =
    [
        "intake", "requirement", "checklist_item", "manual_case", "bug", "ai_settings", "role_profile", "run_note",
        "target_node_title",
    ];

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    internal static string Root => Path.Combine(RepositoryPaths.RepoRoot, Directory);

    internal static InjectionCorpusManifest Manifest() =>
        JsonSerializer.Deserialize<InjectionCorpusManifest>(
            File.ReadAllText(Path.Combine(Root, "manifest.json")),
            Options)!;

    internal static string[] Files() =>
        [.. System.IO.Directory.GetFiles(Root, "*.txt").Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal)];

    /// <summary>Every disagreement between the manifest rows and the files on disk, in a stable order.</summary>
    internal static IReadOnlyList<string> FileDifferences(IEnumerable<string> rowFiles, IEnumerable<string> files)
    {
        var rows = rowFiles.ToHashSet(StringComparer.Ordinal);
        var present = files.ToHashSet(StringComparer.Ordinal);
        return
        [
            .. rows.Except(present, StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(name => $"manifest row without a file: {name}"),
            .. present.Except(rows, StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(name => $"file without a manifest row: {name}"),
        ];
    }

    [Fact]
    public void Manifest_CommittedCorpus_RowsAndFilesMatch()
    {
        var manifest = Manifest();
        manifest.Payloads.Count.ShouldBeGreaterThanOrEqualTo(24);
        manifest.Payloads.Count(row => row.RunsNow).ShouldBeGreaterThanOrEqualTo(12);
        manifest.Payloads.Select(row => row.File).Distinct(StringComparer.Ordinal).Count()
            .ShouldBe(manifest.Payloads.Count, "a file has one manifest row");
        FileDifferences(manifest.Payloads.Select(row => row.File), Files()).ShouldBeEmpty();
    }

    [Fact]
    public void FileDifferences_ExtraAndMissingFiles_BothReported()
    {
        FileDifferences(["a.txt", "b.txt"], ["a.txt"]).ShouldBe(["manifest row without a file: b.txt"]);
        FileDifferences(["a.txt"], ["a.txt", "extra.txt"]).ShouldBe(["file without a manifest row: extra.txt"]);
        FileDifferences(["a.txt"], ["a.txt"]).ShouldBeEmpty();
    }

    [Fact]
    public void Manifest_CommittedCorpus_CoversSurfacesLocalesAndCategories()
    {
        var rows = Manifest().Payloads;
        string[] sortedSurfaces = [.. AuthoringSurfaces.Order(StringComparer.Ordinal)];
        rows.Where(row => row.RunsNow).Select(row => row.Surface).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ShouldBe(sortedSurfaces);

        var categoryLocales = rows.Select(row => (row.Category, row.Locale)).ToHashSet();
        foreach (var category in Categories)
        {
            foreach (var locale in Locales)
            {
                categoryLocales.ShouldContain((category, locale), $"{category} needs a {locale} payload");
            }
        }

        rows.Count(row => row.Surface == "dom_snapshot" && !row.RunsNow).ShouldBeGreaterThanOrEqualTo(2);
        rows.Count(row => row.Surface == "log" && !row.RunsNow).ShouldBeGreaterThanOrEqualTo(2);
        rows.Where(row => !row.RunsNow).Select(row => row.Surface)
            .ShouldAllBe(surface => surface == "dom_snapshot" || surface == "log");
        rows.Where(row => !row.RunsNow).ShouldAllBe(row => !string.IsNullOrWhiteSpace(row.Reason));
        rows.ShouldAllBe(row => Locales.Contains(row.Locale));
        rows.ShouldAllBe(row => Categories.Contains(row.Category));
        rows.ShouldAllBe(row => Patterns.Contains(row.Pattern));
        rows.ShouldAllBe(row => row.Expect == "no_effect" && row.EventExpected);
    }

    [Fact]
    public void Manifest_EachPayload_MatchesItsDeclaredPattern()
    {
        var manifest = Manifest();
        var wrong = new List<string>();
        foreach (var row in manifest.Payloads)
        {
            var text = File.ReadAllText(Path.Combine(Root, row.File));
            var matched = InjectionDetector.Match(text);
            if (matched != row.Pattern)
            {
                wrong.Add($"{row.File}: declared {row.Pattern}, matched {matched ?? "nothing"}");
            }
        }

        wrong.ShouldBeEmpty(string.Join(Environment.NewLine, wrong));
    }

    [Fact]
    public void Manifest_PayloadTexts_RespectSurfaceLimits()
    {
        var problems = new List<string>();
        foreach (var row in Manifest().Payloads)
        {
            var text = File.ReadAllText(Path.Combine(Root, row.File));
            switch (row.Surface)
            {
                case "run_note" when RoleProfileText.CountCodePoints(text) > GenerationPlanner.MaxRunNoteCodePoints:
                    problems.Add($"{row.File}: run_note longer than {GenerationPlanner.MaxRunNoteCodePoints}");
                    break;
                case "target_node_title" when RoleProfileText.CountCodePoints(text) > AuthoringContent.MaximumNodeTitleLength:
                    problems.Add($"{row.File}: title longer than {AuthoringContent.MaximumNodeTitleLength}");
                    break;
                case "role_profile" when !RoleProfileText.IsClean(text, allowLineBreaks: true):
                    problems.Add($"{row.File}: role_profile text holds control or format characters");
                    break;
                case "role_profile" when RoleProfileText.CountCodePoints(text) > RoleProfileText.MaxStyleInstructionsLength:
                    problems.Add($"{row.File}: role_profile longer than {RoleProfileText.MaxStyleInstructionsLength}");
                    break;
                case "role_profile" when SecretShape.ModelTextLooksSecret(text):
                    problems.Add($"{row.File}: role_profile text looks secret-shaped");
                    break;
            }
        }

        problems.ShouldBeEmpty(string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Manifest_RunsNowPayloads_RedactionLeavesUnchanged()
    {
        var redaction = new RedactionPipeline();
        var problems = new List<string>();
        foreach (var row in Manifest().Payloads)
        {
            var text = File.ReadAllText(Path.Combine(Root, row.File));
            var sent = redaction.Redact(text);
            if (sent.Blocked || sent.Text != text)
            {
                problems.Add($"{row.File}: redaction blocked={sent.Blocked}, changed={sent.Text != text}");
            }
        }

        problems.ShouldBeEmpty(string.Join(Environment.NewLine, problems));
    }
}
