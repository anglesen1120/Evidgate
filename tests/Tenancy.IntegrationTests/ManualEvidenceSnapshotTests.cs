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
    // {"canonical_version":2,"manual_run_id":"...0010","release_components_hash":null,"release_id":null,"results":[
    //  {"authoring_version_id":"...0012","executed_at":null,"files":[],"manual_test_case_id":"...0011","result_id":null,
    //   "run_case_id":"...0013","status":null}]}
    private const string Golden =
        "sha256:36bff2bb122565b2c8d9395189f131b43ee95d3efbacef060f3b8ed8743cb8fb";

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

    [Fact]
    public void Hash_CoversFileIdsAndDigests_AndResultsJsonAlwaysNamesFiles()
    {
        var fileA = Guid.Parse("0192f0a0-0000-7000-8000-000000000031");
        var fileB = Guid.Parse("0192f0a0-0000-7000-8000-000000000032");
        var digestA = "sha256:" + new string('a', 64);
        var digestB = "sha256:" + new string('b', 64);
        var withFiles = new ManualSnapshotRow(
            Case, Version, RunCase, Guid.Parse("0192f0a0-0000-7000-8000-000000000033"), "passed",
            "2026-12-24T10:11:12.123456Z",
            [new(fileA, digestA), new(fileB, digestB)]);
        var reversed = withFiles with { Files = [new(fileB, digestB), new(fileA, digestA)] };

        var none = ManualEvidenceSnapshot.ContentHash(Run, null, null, [Absent()]);
        var hashed = ManualEvidenceSnapshot.ContentHash(Run, null, null, [withFiles]);
        hashed.ShouldNotBe(none, "files change the frozen hash");
        ManualEvidenceSnapshot.ContentHash(Run, null, null, [reversed]).ShouldBe(hashed, "file order is canonical");
        ManualEvidenceSnapshot.ContentHash(
                Run, null, null,
                [withFiles with { Files = [new(fileA, digestA), new(fileB, $"sha256:{new string('c', 64)}")] }])
            .ShouldNotBe(hashed, "a different digest changes the frozen hash");
        ManualEvidenceSnapshot.ContentHash(
                Run, null, null,
                [withFiles with { Files = [new(Guid.Parse("0192f0a0-0000-7000-8000-000000000034"), digestA), new(fileB, digestB)] }])
            .ShouldNotBe(hashed, "a different artifact id changes the frozen hash");
        ManualEvidenceSnapshot.ResultsJson([withFiles]).ShouldContain("\"files\":[{\"artifact_id\":");
        ManualEvidenceSnapshot.ResultsJson([Absent()]).ShouldContain("\"files\":[]");
    }
}
