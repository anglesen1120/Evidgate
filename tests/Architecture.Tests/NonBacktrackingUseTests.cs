using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>
/// An instance of the non-backtracking engine that has once matched a span of about 42,500 characters can answer
/// wrong from then on (dotnet/runtime#138791). A new use is listed here with the reason it cannot meet that.
/// </summary>
public sealed class NonBacktrackingUseTests
{
    private static readonly string[] Allowed =
    [
        // Template conformance: author patterns, so the engine must be linear; one instance per call, IsMatch only.
        "src/Modules/Evidgate.Modules.Catalog/Domain/TemplateConformance.cs x1",
    ];

    [Fact]
    public void ProductionSources_UseTheNonBacktrackingEngine_OnlyWhereListed()
    {
        var word = new Regex(@"\bNonBacktracking\b", RegexOptions.CultureInvariant);

        var uses = SolutionLayout.ProductionSources()
            .Select(source => (source.Path, Count: source.Text.Split('\n')
                .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                .Sum(line => word.Count(line))))
            .Where(use => use.Count > 0)
            .Select(use => $"{use.Path} x{use.Count}")
            .ToArray();

        uses.ShouldBe(Allowed);
    }
}
