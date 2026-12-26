using System.Globalization;
using Evidgate.GoldenHarness;
using Shouldly;
using Xunit;
using static GoldenHarness.UnitTests.TempCorpus;

namespace GoldenHarness.UnitTests;

/// <summary>A case has one owner: another runner named in <c>case.json</c>, or a parser registered here.</summary>
public sealed class OwnedElsewhereTests : IDisposable
{
    private readonly string _root = NewRoot();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Case_OwnedByTheAdapter_IsElsewhereAndStrictStaysGreen()
    {
        Write("playwright-reporter", """, "runner":"adapter-playwright" """);

        var (exitCode, output) = Run();

        exitCode.ShouldBe(0, output);
        output.ShouldContain("ELSEWHERE");
        output.ShouldContain("replayed by adapter-playwright");
        output.ShouldContain("0 pending, 0 error, 1 elsewhere");
    }

    [Fact]
    public void Case_OwnedByTheAdapterWithARegisteredParser_IsAnError()
    {
        Write(GoldenParsers.PytestParserId, """, "runner":"adapter-playwright" """);

        var (exitCode, output) = Run();

        exitCode.ShouldBe(1);
        output.ShouldContain("cannot also name runner 'adapter-playwright'");
    }

    [Theory]
    [InlineData(""", "runner":"adapter-pytest" """, "field 'runner', when present")]
    [InlineData(""", "runner":"adapter-playwright", "parser_status":"pending" """, "declares both")]
    public void Case_WithAnUnreadableOwner_IsRefusedByName(string members, string reason)
    {
        Write("playwright-reporter", members);

        var (exitCode, output) = Run();

        exitCode.ShouldBe(1);
        output.ShouldContain("playwright-reporter/happy");
        output.ShouldContain(reason);
    }

    [Fact]
    public void Case_OwnedByTheAdapterOutsideItsDirectory_IsAnError()
    {
        Write("playwright-reporter", """, "runner":"adapter-playwright" """, producer: "playwright-json");

        var (exitCode, output) = Run();

        exitCode.ShouldBe(1, output);
        output.ShouldContain("playwright-json/happy");
        output.ShouldContain("replays only the cases under 'playwright-reporter'");
    }

    private void Write(string parserId, string members, string producer = "playwright-reporter")
    {
        var caseJson = $$"""{"producer_id":"p","parser_id":"{{parserId}}","parser_version":"1","rationale":"r"{{members}}}""";
        WriteCaseFiles(CaseDirectory(_root, producer, "happy"), caseJson, reports: "report.xml");
    }

    private (int ExitCode, string Output) Run()
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var exitCode = HarnessRunner.Run(["--fixtures", _root, "--strict"], GoldenParsers.Create(), writer);
        return (exitCode, writer.ToString());
    }
}
