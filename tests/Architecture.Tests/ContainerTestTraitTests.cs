using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>
/// A test class that takes a container fixture needs a daemon. Untagged, it fails only in the run without one.
/// Read from source: this project references no integration assembly.
/// </summary>
public sealed partial class ContainerTestTraitTests
{
    /// <summary>Its database test is tagged itself; the other tests never start the lazy container.</summary>
    private static readonly string[] TaggedPerMethod = ["Hosts.IntegrationTests.MetricCatalogueTests"];

    [Fact]
    public void ClassTakingAContainerFixture_CarriesTheDockerTrait()
    {
        var classes = Classes();
        IEnumerable<TestClass> Chain(string key)
        {
            while (classes.TryGetValue(key, out var found))
            {
                yield return found;
                key = found.Base;
            }
        }

        var guarded = classes.Keys.Where(key => Chain(key).Any(c => c.Takes) && Chain(key).Any(c => c.Tests)).ToList();

        guarded.Count.ShouldBeGreaterThan(500, "the scan lost the test classes");
        guarded.Where(key => !Chain(key).Any(c => c.Tagged)).Except(TaggedPerMethod).Order(StringComparer.Ordinal)
            .ShouldBeEmpty("tag these with [Trait(\"Category\", \"Docker\")]");
    }

    /// <summary>Every test-project class by name, partial declarations merged.</summary>
    private static Dictionary<string, TestClass> Classes()
    {
        var sources = SolutionLayout.SourceFiles("tests")
            .Select(path => (Project: path.Split('/')[1], Text: File.ReadAllText(Path.Combine(SolutionLayout.RepoRoot, path))))
            .ToList();
        var fixtures = string.Join('|', sources.SelectMany(s => ContainerFixture().Matches(s.Text)).Select(m => m.Groups["name"].Value));
        var classes = new Dictionary<string, TestClass>(StringComparer.Ordinal);
        foreach (var (project, text) in sources)
        {
            var declarations = Declaration().Matches(text);
            for (var i = 0; i < declarations.Count; i++)
            {
                var end = i + 1 < declarations.Count ? declarations[i + 1].Index : text.Length;
                var body = text[declarations[i].Index..end];
                var name = declarations[i].Groups["name"].Value;
                var seen = classes.GetValueOrDefault($"{project}.{name}") ?? new TestClass(false, false, false, string.Empty);
                var parent = Regex.Match(body, $@"class\s+{name}\b(?:<[^>\n]*>)?(?:\([^)]*\))?\s*:\s*(\w+)").Groups[1].Value;
                classes[$"{project}.{name}"] = new TestClass(
                    seen.Tests || TestMethod().IsMatch(body),
                    seen.Tagged || DockerTrait().IsMatch(declarations[i].Groups["attributes"].Value),
                    seen.Takes || Regex.IsMatch(body, $@"(class|public|protected)\s+{name}\s*\([^)]*\b({fixtures})\b"),
                    parent.Length > 0 ? $"{project}.{parent}" : seen.Base);
            }
        }

        return classes;
    }

    [GeneratedRegex(@"class\s+(?<name>\w+Fixture)\b[^{\n]*\bIAsyncLifetime")]
    private static partial Regex ContainerFixture();

    [GeneratedRegex(@"^(?<attributes>(?:(?:\[|//).*\n)*)(?:public|internal)[^\n(:{=]*?\bclass\s+(?<name>\w+)", RegexOptions.Multiline)]
    private static partial Regex Declaration();

    [GeneratedRegex(@"\[(Fact|Theory)\b")]
    private static partial Regex TestMethod();

    [GeneratedRegex(@"Trait\(""Category"",\s*""Docker""\)")]
    private static partial Regex DockerTrait();

    private sealed record TestClass(bool Tests, bool Tagged, bool Takes, string Base);
}
