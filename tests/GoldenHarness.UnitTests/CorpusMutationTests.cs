using System.Globalization;
using Evidgate.GoldenHarness;
using Shouldly;
using Xunit;
using static GoldenHarness.UnitTests.TempCorpus;

namespace GoldenHarness.UnitTests;

/// <summary>
/// The stage must be able to fail: each test breaks one thing in a copy of a committed case and expects
/// the run to go red naming the case and what broke. The untouched copy passing is the control.
/// </summary>
public sealed class CorpusMutationTests : IDisposable
{
    private const string Case = "junit-pytest/ci-pytest";

    private readonly string _root = NewRoot();
    private readonly string _directory;

    public CorpusMutationTests()
    {
        _directory = CopySeededCase(_root, "junit-pytest", "ci-pytest");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Copy_Untouched_Passes()
    {
        var (exitCode, output) = Run();

        exitCode.ShouldBe(0, output);
        output.ShouldContain("1 passed");
    }

    [Fact]
    public void Status_Flipped_FailsNamingCaseAndField()
    {
        Rewrite("expected.json", "\"normalised_status\":\"failed\"", "\"normalised_status\":\"passed\"");

        var (exitCode, output) = Run();

        exitCode.ShouldBe(1);
        output.ShouldContain($"diff {Case}: event 1 field normalised_status (status_mismatch) expected=passed observed=failed");
    }

    [Fact]
    public void Event_Missing_FromTheReport_FailsNamingCaseAndEvent()
    {
        Rewrite(
            "report.xml",
            "<testcase classname=\"test_ledger\" name=\"test_total_adds_entries\" time=\"0.000\" />",
            string.Empty);

        var (exitCode, output) = Run();

        exitCode.ShouldBe(1);
        output.ShouldContain($"diff {Case}: event");
        output.ShouldContain("(missing_event)");
    }

    [Theory]
    [InlineData("report.xml", "no original report file")]
    [InlineData("expected.json", "expected.json is missing")]
    public void File_Missing_FailsNamingCaseAndFile(string file, string reason)
    {
        File.Delete(Path.Combine(_directory, file));

        var (exitCode, output) = Run();

        exitCode.ShouldBe(1);
        output.ShouldContain(Case);
        output.ShouldContain(reason);
    }

    [Fact]
    public void Link_NestedBelowTheCase_FailsNamingCaseAndPath()
    {
        var nested = Directory.CreateDirectory(Path.Combine(_directory, "attachments", "traces")).FullName;
        var link = Path.Combine(nested, "linked.xml");
        File.CreateSymbolicLink(link, Path.Combine(_directory, "report.xml"));

        var (exitCode, output) = Run();

        exitCode.ShouldBe(1);
        output.ShouldContain(Case);
        output.ShouldContain($"'{link}' is a symbolic link");
    }

    [Fact]
    public void Document_OverTheByteBound_FailsNamingCaseAndFile()
    {
        File.WriteAllText(Path.Combine(_directory, "expected.json"), new string(' ', (1024 * 1024) + 1));

        var (exitCode, output) = Run();

        exitCode.ShouldBe(1);
        output.ShouldContain(Case);
        output.ShouldContain("'expected.json' is 1048577 bytes, over the 1048576 byte bound");
    }

    private void Rewrite(string file, string from, string to)
    {
        var path = Path.Combine(_directory, file);
        var text = File.ReadAllText(path);
        text.ShouldContain(from);
        File.WriteAllText(path, text.Replace(from, to, StringComparison.Ordinal));
    }

    private (int ExitCode, string Output) Run()
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var exitCode = HarnessRunner.Run(["--fixtures", _root, "--strict"], GoldenParsers.Create(), writer);
        return (exitCode, writer.ToString());
    }
}
