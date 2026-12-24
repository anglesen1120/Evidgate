using Evidgate.Modules.Catalog.Domain;
using Shouldly;
using Xunit;

namespace Catalog.UnitTests;

/// <summary>
/// The assertion scan runs on files a CI job pushes, so crafted text must not make it quadratic or recurse without
/// bound, and whatever it gives up on must be reported as unreliable.
/// </summary>
public sealed class AssertionExtractorCostTests
{
    private const int Repeats = 150_000;

    [Theory]
    [InlineData("python", ".assert(//")]
    [InlineData("typescript", "expect(a /*")]
    [InlineData("typescript", "expect(a //")]
    [InlineData("typescript", ".should(/*")]
    public async Task UnclosedCalls_StopTheScan_InsteadOfRescanningThePerCallRest(string language, string unit)
    {
        var source = string.Concat(Enumerable.Repeat(unit, Repeats));

        var extraction = await ScanAsync(language, source);

        extraction.Reliable.ShouldBeFalse();
    }

    [Fact]
    public async Task EndlessResolvesChain_IsCutOff()
    {
        var source = "expect(a)" + string.Concat(Enumerable.Repeat(".resolves", Repeats)) + ".toBe(1);";

        var extraction = await ScanAsync("typescript", source);

        extraction.Reliable.ShouldBeFalse();
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public async Task NestedSubjects_AreFollowedToABoundedDepth(int levels, bool reliable)
    {
        var source = string.Concat(Enumerable.Repeat("expect(", levels)) + "a"
            + string.Concat(Enumerable.Repeat(").toBe(1)", levels));

        var extraction = await ScanAsync("typescript", source);

        extraction.Reliable.ShouldBe(reliable);
        extraction.Descriptors.Count.ShouldBe(5);
    }

    // A quadratic scan of these inputs takes hours; the bound only has to tell the two apart.
    private static async Task<AssertionExtraction> ScanAsync(string language, string source) =>
        await Task.Run(() => AssertionExtractor.Extract(language == "python" ? "pytest" : "playwright", source, language))
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
}
