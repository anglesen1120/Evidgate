using System.Globalization;
using Evidgate.GoldenHarness;
using Shouldly;
using Xunit;
using static GoldenHarness.UnitTests.TempCorpus;

namespace GoldenHarness.UnitTests;

/// <summary>
/// The committed corpus driven through the real mapper table the console tool runs with. This is the
/// corpus-level proof that the checked-in expectations are what the production mapping code produces, not what a
/// test helper claims.
/// </summary>
public sealed class GoldenParsersTests
{
    [Fact]
    public void Registry_Registers_The_Pytest_Dialect()
    {
        GoldenParsers.Create().TryGet(GoldenParsers.PytestParserId, out var parse).ShouldBeTrue();
        parse.ShouldNotBeNull();
    }

    [Fact]
    public void Corpus_Under_Strict_Passes_With_Nothing_Pending()
    {
        var (exitCode, output) = Run("--fixtures", SeededFixtures, "--strict");

        exitCode.ShouldBe(0, output);
        foreach (var name in new[] { "happy", "ci-pytest", "ci-xunit", "ci-unicode" })
        {
            RowFor(output, "junit-pytest/" + name).ShouldContain("PASS");
        }

        RowFor(output, "playwright-reporter/ci-run").ShouldContain("ELSEWHERE");
        RowFor(output, "playwright-reporter/ci-shards").ShouldContain("ELSEWHERE");
        output.ShouldContain("0 pending");
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("ci-malformed")]
    [InlineData("ci-doctype")]
    public void Refused_Report_Passes_Only_As_Declared_Malformed(string name)
    {
        var (exitCode, output) = Run("--fixtures", SeededFixtures, "--producer", GoldenParsers.PytestParserId);

        exitCode.ShouldBe(0, output);
        RowFor(output, "junit-pytest/" + name).ShouldContain("declared malformed; parser refused the report");
    }

    private static (int ExitCode, string Output) Run(params string[] args)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var exitCode = HarnessRunner.Run(args, GoldenParsers.Create(), writer);
        return (exitCode, writer.ToString());
    }

    private static string RowFor(string output, string fixture) =>
        output.Split('\n').Single(line =>
            line.StartsWith(fixture, StringComparison.Ordinal)
            && line.Length > fixture.Length
            && line[fixture.Length] == ' ');
}
