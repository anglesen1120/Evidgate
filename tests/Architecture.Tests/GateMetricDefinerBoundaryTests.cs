using Shouldly;
using Xunit;

namespace Architecture.Tests;

/// <summary>
/// Each definer of the platform gate metric store has one caller in <c>src/</c>. The application role may execute the
/// read definer, so a second caller would publish platform numbers on a path no operator gate guards.
/// </summary>
public sealed class GateMetricDefinerBoundaryTests
{
    private const string Module = "src/Modules/Evidgate.Modules.Usage/";

    [Theory]
    [InlineData("read_gate_metric_snapshots", "GateMetricSnapshotReader.cs")]
    [InlineData("record_gate_metric_snapshot(", "GateMetricSnapshotWriter.cs")]
    [InlineData("gate_metric_org_ids", "GateMetricOrgSource.cs")]
    [InlineData("gate_metric_script_org_ids", "GateMetricOrgSource.cs")]
    public void TheDefinerHasOneCaller(string definer, string file)
    {
        var naming = SolutionLayout.SourceFiles("src")
            .Where(path => File.ReadAllText(Path.Combine(SolutionLayout.RepoRoot, path))
                .Contains("evidgate." + definer, StringComparison.Ordinal))
            .ToList();

        var only = naming.ShouldHaveSingleItem();
        only.ShouldStartWith(Module);
        only.ShouldEndWith("/" + file);
    }
}
