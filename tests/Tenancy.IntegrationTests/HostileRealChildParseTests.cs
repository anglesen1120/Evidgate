using System.Diagnostics;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Infrastructure.Parsing.Runner;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// AC7 over the real child: every parse-driven and complete-media manifest row and the generated memory and nesting
/// shapes run through <c>Evidgate.Parser.dll</c> via <see cref="ChildProcessParseRunner"/> with the production default
/// runner options (the child path and a private temp root differ; the two attribute shapes also get longer time
/// limits) and the production raw-report byte cap. Each
/// rejection is the mapped reason. Child teardown, an empty temp root and a generous worker working-set growth bound are
/// asserted per case; the worker pid and start time are only printed.
/// </summary>
[Collection(ExclusiveTenancySuite.Name)]
[Trait("Category", "Hostile")]
public sealed class HostileRealChildParseTests(GeneratedHostileFixtures generated) : IClassFixture<GeneratedHostileFixtures>
{
    private const long MaxWorkerGrowthBytes = 256L * 1024 * 1024;

    // A slow host spends the default CPU seconds on the attribute shapes before they fill the heap. Those rows are
    // about the memory limit, so their time limits are widened until time cannot decide them.
    private const int MemoryDecidesCpuSeconds = 120;
    private const int MemoryDecidesWallClockSeconds = 150;

    private static string ChildPath => ParseChildAssembly.Locate();

    private static long RawReportCap => ArtifactKindDefaults.Resolve(ArtifactKind.RawReport, null)!.MaxBytes;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The parse-driven manifest rows: positive control and refusals, run through the real child.</summary>
    public static TheoryData<string> ParseDrivenRows()
    {
        var data = new TheoryData<string>();
        foreach (var entry in HostileFixtureCorpus.All.Where(entry => entry.IsParseDriven))
        {
            data.Add(entry.File);
        }

        return data;
    }

    /// <summary>The complete-path media rows: the child's fail-closed sniff refuses each declared media type.</summary>
    public static TheoryData<string> CompleteMediaRows()
    {
        var data = new TheoryData<string>();
        foreach (var entry in HostileFixtureCorpus.All.Where(entry =>
                     entry.IsCompleteDriven && entry.ExpectedFailureCode != "too_large"))
        {
            data.Add(entry.File);
        }

        return data;
    }

    /// <summary>The generated shapes: profile name (string because the enum is internal), file name and limit reason.</summary>
    public static TheoryData<string, string, string> GeneratedShapeRows() => new()
    {
        { nameof(ParseRunnerProfile.Json), HostileGeneratedShapes.DenseJsonFile, ParseRunRejection.Oom },
        { nameof(ParseRunnerProfile.Xml), HostileGeneratedShapes.DenseAttributesFile, ParseRunRejection.Oom },
        { nameof(ParseRunnerProfile.Xml), HostileGeneratedShapes.HugeAttributesFile, ParseRunRejection.Oom },
        { nameof(ParseRunnerProfile.Archive), HostileGeneratedShapes.NestedArchiveFile, "nesting_exceeded" },
        { nameof(ParseRunnerProfile.Xml), HostileGeneratedShapes.DeepNestingFile, "depth_exceeded" },
    };

    [Theory]
    [MemberData(nameof(ParseDrivenRows))]
    public async Task ManifestParseRow_EndsWithTheMappedReason_AndTheWorkerSurvives(string file)
    {
        var entry = HostileFixtureCorpus.Entry(file);
        var path = entry.Generated ? generated.PathOf(file) : HostileFixtureCorpus.PathOf(entry);
        var profile = entry.DrivenThrough == HostileFixture.EnumerateMode
            ? ParseRunnerProfile.Archive
            : ParseRunnerProfile.Xml;

        var result = await RunObservedAsync(profile, mediaType: null, path, file);
        var reason = FailureReason(result);

        if (entry.IsAccepted)
        {
            var succeeded = result.ShouldBeOfType<ParseRunSucceeded>($"{file} is the accepted positive control");
            reason.ShouldBeNull($"{file} must not carry a rejection record");
            succeeded.Records.ShouldNotBeEmpty("the positive control streams its archive entries");
        }
        else
        {
            reason.ShouldBe(entry.ExpectedFailureCode, $"{file} must end with the manifest's mapped reason");
        }
    }

    [Theory]
    [MemberData(nameof(CompleteMediaRows))]
    public async Task CompleteMediaRow_IsRefusedByTheChildsSniff(string file)
    {
        var entry = HostileFixtureCorpus.Entry(file);

        var result = await RunObservedAsync(
            ParseRunnerProfile.Xml,
            entry.DeclaredMediaType,
            HostileFixtureCorpus.PathOf(entry),
            file);

        FailureReason(result).ShouldBe(entry.ExpectedFailureCode);
    }

    /// <summary>
    /// A binary whose declared type matches its bytes passes the sniff; the XML reader is the second barrier.
    /// </summary>
    [Theory]
    [InlineData("media_pdf.pdf", "application/pdf")]
    [InlineData("media_webp.webp", "image/webp")]
    public async Task HonestlyDeclaredBinary_EndsMalformedInTheChild(string file, string mediaType)
    {
        var entry = HostileFixtureCorpus.Entry(file);

        var result = await RunObservedAsync(
            ParseRunnerProfile.Xml,
            mediaType,
            HostileFixtureCorpus.PathOf(entry),
            file);

        FailureReason(result).ShouldBe("malformed");
    }

    [Theory]
    [MemberData(nameof(GeneratedShapeRows))]
    public async Task GeneratedLimitShape_EndsRejected_AndTheWorkerSurvives(string profileName, string file, string expected)
    {
        var profile = Enum.Parse<ParseRunnerProfile>(profileName);
        var path = generated.PathOf(file);
        var memoryDecides = file is HostileGeneratedShapes.DenseAttributesFile or HostileGeneratedShapes.HugeAttributesFile;

        var result = await RunObservedAsync(profile, mediaType: null, path, file, memoryDecides);

        FailureReason(result).ShouldBe(expected, $"{file} must end as the documented limit rejection");
    }

    /// <summary>
    /// Working-set deltas are too noisy to tell a buffered archive from a streamed one, so the worker's own managed
    /// allocations are bounded by half the input: it may only pipe the bytes through.
    /// </summary>
    [Fact]
    public async Task LargeNestedArchive_IsRejected_WithoutTheWorkerBufferingIt()
    {
        var file = HostileGeneratedShapes.LargeNestedArchiveFile;
        var path = generated.PathOf(file);
        new FileInfo(path).Length.ShouldBeGreaterThan(HostileGeneratedShapes.LargeLeafBytes);
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);

        var result = await RunObservedAsync(ParseRunnerProfile.Archive, mediaType: null, path, file);

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        FailureReason(result).ShouldBe("nesting_exceeded");
        allocated.ShouldBeLessThan(
            HostileGeneratedShapes.LargeLeafBytes / 2,
            $"the worker allocated {allocated} bytes while {new FileInfo(path).Length} bytes passed through");
    }

    /// <summary>
    /// The production caps and the complete-path size row: <c>oversized.bin</c> is refused <c>too_large</c> by the
    /// complete path's kind cap (<c>HostileFixtureTests.CompletePathRejectsAllCorpusObjects</c>), not by the child,
    /// because the production raw-report cap (256 MiB) is well above its 8 KiB.
    /// </summary>
    [Fact]
    public void OversizedRow_IsCompletePathPolicy_NotTheChildsRawReportCap()
    {
        var entry = HostileFixtureCorpus.Entry(GenerateOversizedFixture.FileName);
        entry.IsCompleteDriven.ShouldBeTrue();
        entry.ExpectedFailureCode.ShouldBe("too_large");
        RawReportCap.ShouldBe(256L * 1024 * 1024);
        GenerateOversizedFixture.DeclaredBytes.ShouldBeGreaterThan(HostileFixtureCorpus.KindCapBytes);
        ((long)GenerateOversizedFixture.DeclaredBytes).ShouldBeLessThanOrEqualTo(RawReportCap);
        new ParseRunnerOptions().ChildPath.ShouldBe(ParseRunnerOptions.DefaultChildPath);
        new ParseRunnerOptions().CpuSeconds.ShouldBe(ParseRunnerOptions.DefaultCpuSeconds);
        new ParseRunnerOptions().WallClockSeconds.ShouldBe(ParseRunnerOptions.DefaultWallClockSeconds);
        new ParseRunnerOptions().MemoryLimitBytes.ShouldBe(ParseRunnerOptions.DefaultMemoryLimitBytes);
    }

    /// <summary>The referenced row is owned by the secret-scan story and is deliberately never given to the child.</summary>
    [Fact]
    public void ReferencedRow_IsNotDrivenThroughTheChild()
    {
        var entry = HostileFixtureCorpus.Entry("planted_secret.txt");

        entry.IsReferenced.ShouldBeTrue();
        entry.IsParseDriven.ShouldBeFalse();
        entry.IsCompleteDriven.ShouldBeFalse();
        File.ReadAllText(HostileFixtureCorpus.PathOf(entry)).ShouldContain("EVIDGATE-DUMMY-NOT-A-SECRET");
    }

    private static async Task<ParseRunResult> RunObservedAsync(
        ParseRunnerProfile profile,
        string? mediaType,
        string path,
        string file,
        bool memoryDecides = false)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "evidgate-parse-root-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        var observation = new HostileChildObservation(ChildPath);
        var options = new ParseRunnerOptions { ChildPath = ChildPath, TempRoot = tempRoot };
        if (memoryDecides)
        {
            options.CpuSeconds = MemoryDecidesCpuSeconds;
            options.WallClockSeconds = MemoryDecidesWallClockSeconds;
        }

        using var self = Process.GetCurrentProcess();
        using var runner = new ChildProcessParseRunner(options, ChildCommandLine.ForOptions)
        {
            ChildStarted = observation.Capture,
        };
        // This test process is the Worker: a run that returns here is the proof it survived. Pid and start time are
        // printed for the record; comparing them with themselves would prove nothing.
        var workingSetBefore = self.WorkingSet64;

        try
        {
            using var input = File.OpenRead(path);
            var result = await runner.RunAsync(
                new ParseRunRequest(profile, RawReportCap, mediaType, input),
                Token);

            // Process caches its figures until refreshed.
            self.Refresh();
            var workingSetAfter = self.WorkingSet64;
            observation.Pid.ShouldNotBeNull("the runner hook must have captured the child pid");
            observation.IsAlive().ShouldBeFalse($"child pid {observation.Pid} must be gone after the run");
            Directory.EnumerateFileSystemEntries(tempRoot).ShouldBeEmpty("the child temp root must be cleaned");
            if (OperatingSystem.IsLinux())
            {
                observation.Source.ShouldBe("proc-vmhwm");
                observation.PeakRssBytes.ShouldBeGreaterThan(0, "Linux /proc reports the child's peak RSS");
            }

            var growth = workingSetAfter - workingSetBefore;
            growth.ShouldBeLessThanOrEqualTo(
                MaxWorkerGrowthBytes,
                $"{file}: worker working set grew by {growth} bytes (before {workingSetBefore}, after {workingSetAfter})");

            TestContext.Current.TestOutputHelper?.WriteLine(
                $"{file}: childPid={observation.Pid} childPeakRss={observation.PeakRssBytes} source={observation.Source} " +
                $"workerPid={self.Id} workerStarted={self.StartTime:O} " +
                $"workerWsBefore={workingSetBefore} workerWsAfter={workingSetAfter} growth={growth}");
            return result;
        }
        finally
        {
            await observation.DisposeAsync();
            TryDeleteDirectory(tempRoot);
        }
    }

    private static string? FailureReason(ParseRunResult result) => result switch
    {
        ParseRunSucceeded succeeded => ChildRejectionRecord.ReasonIn(succeeded),
        ParseRunFailed failed when ParseRunRejection.TryMap(failed, out var mapped) => mapped,
        ParseRunFailed failed => throw new InvalidOperationException(
            $"the parser child did not start ({failed.Failure}); no verdict may be inferred"),
        _ => throw new InvalidOperationException("the run answered no known result"),
    };

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
