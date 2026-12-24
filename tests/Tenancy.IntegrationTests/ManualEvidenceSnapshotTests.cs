using Evidgate.Modules.Authoring.Application.ManualRuns;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The frozen-evidence content hash: golden vector computed independently over the canonical JSON, order
/// independence, explicit nulls and every member changing the digest.
/// </summary>
public sealed class ManualEvidenceSnapshotTests
{
    private static readonly Guid Run = Guid.Parse("0192f0a0-0000-7000-8000-000000000010");
    private static readonly Guid Case = Guid.Parse("0192f0a0-0000-7000-8000-000000000011");
    private static readonly Guid Version = Guid.Parse("0192f0a0-0000-7000-8000-000000000012");
    private static readonly Guid RunCase = Guid.Parse("0192f0a0-0000-7000-8000-000000000013");

    // sha256 of:
    // {"manual_run_id":"...0010","release_components_hash":null,"release_id":null,"results":[{"authoring_version_id":"...0012",
    //  "executed_at":null,"manual_test_case_id":"...0011","result_id":null,"run_case_id":"...0013","status":null}]}
    private const string Golden =
        "sha256:9b6a8ee15353333b7b8ad8ad23d6d7ef43a61c6871f75659f4f1a8e5c991738e";

    private static ManualSnapshotRow Absent() => new(Case, Version, RunCase, null, null, null);

    [Fact]
    public void Hash_MatchesIndependentGoldenVector_AndIgnoresInputOrder()
    {
        var first = new ManualSnapshotRow(
            Guid.Parse("0192f0a0-0000-7000-8000-000000000001"),
            Version,
            RunCase,
            Guid.Parse("0192f0a0-0000-7000-8000-000000000003"),
            "passed",
            "2026-12-24T10:11:12.123456Z");

        ManualEvidenceSnapshot.ContentHash(Run, null, null, [Absent()]).ShouldBe(Golden);
        ManualEvidenceSnapshot.ContentHash(
                Run,
                null,
                null,
                [first, Absent()])
            .ShouldBe(ManualEvidenceSnapshot.ContentHash(
                Run,
                null,
                null,
                [Absent(), first]));

        ManualEvidenceSnapshot.ResultsJson([first, Absent()]).ShouldStartWith("[{\"manual_test_case_id\":\"0192f0a0-0000-7000-8000-000000000001\"");

        var unbound = ManualEvidenceSnapshot.ContentHash(Run, null, null, [Absent()]);
        var bound = ManualEvidenceSnapshot.ContentHash(Run, Guid.Parse("0192f0a0-0000-7000-8000-000000000020"), "sha256:" + new string('a', 64), [Absent()]);
        bound.ShouldNotBe(unbound);
        ManualEvidenceSnapshot.ContentHash(Run, Guid.Parse("0192f0a0-0000-7000-8000-000000000020"), "sha256:" + new string('b', 64), [Absent()])
            .ShouldNotBe(bound);
        ManualEvidenceSnapshot.ContentHash(Run, null, null, [new(Case, Version, RunCase, null, "passed", null)])
            .ShouldNotBe(unbound);
    }
}
