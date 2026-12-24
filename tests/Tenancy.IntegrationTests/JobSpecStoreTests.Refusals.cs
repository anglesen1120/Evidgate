using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Every refusal the writer owes before it inserts: schema violations, run-pin mismatches, secret-shaped values
/// and the namespace check, each answering a safe path and a closed reason and writing no row.
/// </summary>
public sealed partial class JobSpecStoreTests
{
    [Fact]
    public async Task MismatchedRevisionsRefsAndNamespace_PathPerField_NoRow()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var spec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision);

        await AssertRefusedAsync(
            world, runId, spec with { SuiteRevisionId = world.OtherSuiteRevision },
            "/suite_revision_id", JobSpecRules.SuiteRevisionMismatch);
        await AssertRefusedAsync(
            world, runId, spec with { EnvironmentRevisionId = world.NextEnvironmentRevision },
            "/environment_revision_id", JobSpecRules.EnvironmentRevisionMismatch);
        await AssertRefusedAsync(
            world, runId, spec with { SecretRefs = ["secret:ONLY_PROD"] },
            "/secret_refs/0", JobSpecRules.SecretRefUndeclared);
        await AssertRefusedAsync(
            world, runId, spec with { RunNamespace = JobSpec.NamespaceOf(Guid.CreateVersion7()) },
            "/run_namespace", JobSpecRules.RunNamespaceMismatch);

        var prodRun = await world.SeedRunAsync(world.SuiteRevision, world.ProductionEnvironmentRevision);
        var prodSpec = JobSpecSamples.Valid(prodRun, world.SuiteRevision, world.ProductionEnvironmentRevision);
        await AssertRefusedAsync(
            world, prodRun, prodSpec with { SecretRefs = ["secret:API_TOKEN"] },
            "/secret_refs/0", JobSpecRules.SecretRefUndeclared);
    }

    [Fact]
    public async Task DuplicateSecretRefs_CommitMismatchAndDigestMismatch_PathPerField_NoRow()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var spec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision);

        var duplicate = await world.WriteAsync(runId, spec with { SecretRefs = ["secret:API_TOKEN", "secret:API_TOKEN"] });
        duplicate.IsSuccess.ShouldBeFalse();
        duplicate.Error!.Code.ShouldBe(JobSpecRules.InvalidCode);
        duplicate.Error.Status.ShouldBe(422);
        duplicate.Error.Details!.ShouldContain(detail => detail.Path.StartsWith("/secret_refs", StringComparison.Ordinal));
        (await world.CountAsync()).ShouldBe(0);

        await AssertRefusedAsync(
            world, runId, spec with { AppDigest = JobSpecSamples.OtherDigest },
            "/app_digest", JobSpecRules.AppDigestMismatch);

        var pinnedRun = await world.SeedRunAsync(
            world.SuiteRevision, world.EnvironmentRevision, testCommit: JobSpecSamples.Commit);
        var pinnedSpec = JobSpecSamples.Valid(pinnedRun, world.SuiteRevision, world.EnvironmentRevision);
        await AssertRefusedAsync(
            world, pinnedRun, pinnedSpec with { Commit = JobSpecSamples.OtherCommit },
            "/commit", JobSpecRules.CommitMismatch);
    }

    [Fact]
    public async Task SecretShapedValues_RefusedWithPathAndNoEcho_NoRow()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var spec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision);
        var secret = JobSpecSamples.SecretValue;
        var cases = new (JobSpec Spec, string Path)[]
        {
            (spec with { Repo = "https://github.com/acme/" + secret }, "/repo"),
            (spec with { Prepare = [new JobSpecStep<InstallDependenciesParams>("install_dependencies", new InstallDependenciesParams("workspace/" + secret))] }, "/prepare/0/params/directory"),
            (spec with { Execute = [new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams(["tests/" + secret + ".ts"]))] }, "/execute/0/params/selectors/0"),
            (spec with { ArtifactPolicy = spec.ArtifactPolicy with { AllowPaths = ["results/" + secret + "/out.png"] } }, "/artifact_policy/allow_paths/0"),
            (spec with { SecretRefs = ["secret:" + secret] }, "/secret_refs/0"),
        };

        foreach (var (candidate, path) in cases)
        {
            var result = await world.WriteAsync(runId, candidate);
            result.IsSuccess.ShouldBeFalse(path);
            result.Error!.Code.ShouldBe(JobSpecRules.InvalidCode);
            result.Error.Status.ShouldBe(422);
            result.Error.Details!.ShouldContain(detail => detail.Path == path && detail.Reason == JobSpecRules.SecretValueDetected);
            var rendered = result.Error.Message + " " + string.Join(
                " ", result.Error.Details!.Select(detail => detail.Path + " " + detail.Reason));
            rendered.ShouldNotContain(secret);
        }

        (await world.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task SchemaViolation_RefusedWithSafePathAndClosedReason_NoRow()
    {
        await using var world = await StartAsync();
        var runId = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var spec = JobSpecSamples.Valid(runId, world.SuiteRevision, world.EnvironmentRevision);

        var result = await world.WriteAsync(
            runId, spec with { Engine = new JobSpecEngine("playwright", "latest", JobSpecSamples.EngineDigest) });

        result.IsSuccess.ShouldBeFalse();
        result.Error!.Code.ShouldBe(JobSpecRules.InvalidCode);
        result.Error.Status.ShouldBe(422);
        result.Error.Details!.ShouldContain(detail => detail.Path == "/engine/version" && detail.Reason.Length > 0);
        (await world.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task CommitPin_MatchesCaseInsensitively_AndNullRunCommitAcceptsAny()
    {
        await using var world = await StartAsync();
        var pinnedRun = await world.SeedRunAsync(
            world.SuiteRevision, world.EnvironmentRevision, testCommit: JobSpecSamples.Commit.ToUpperInvariant());
        var pinnedSpec = JobSpecSamples.Valid(pinnedRun, world.SuiteRevision, world.EnvironmentRevision);
        var pinned = await world.WriteAsync(pinnedRun, pinnedSpec);

        var unpinnedRun = await world.SeedRunAsync(world.SuiteRevision, world.EnvironmentRevision);
        var unpinned = await world.WriteAsync(
            unpinnedRun,
            JobSpecSamples.Valid(unpinnedRun, world.SuiteRevision, world.EnvironmentRevision) with { Commit = JobSpecSamples.OtherCommit });

        pinned.IsSuccess.ShouldBeTrue(pinned.Error?.Message);
        unpinned.IsSuccess.ShouldBeTrue(unpinned.Error?.Message);
        (await world.CountAsync()).ShouldBe(2);
    }

    [Fact]
    public async Task NoSha256Components_RunAcceptsAnyWellFormedDigest()
    {
        await using var world = await StartAsync();
        var pendingRun = await world.SeedRunAsync(
            world.SuiteRevision, world.EnvironmentRevision, componentsJson: """{"api":"pending"}""");
        var emptyRun = await world.SeedRunAsync(
            world.SuiteRevision, world.EnvironmentRevision, componentsJson: """{}""");

        var pending = await world.WriteAsync(
            pendingRun,
            JobSpecSamples.Valid(pendingRun, world.SuiteRevision, world.EnvironmentRevision) with { AppDigest = JobSpecSamples.OtherDigest });
        var empty = await world.WriteAsync(
            emptyRun,
            JobSpecSamples.Valid(emptyRun, world.SuiteRevision, world.EnvironmentRevision) with { AppDigest = JobSpecSamples.OtherDigest });

        pending.IsSuccess.ShouldBeTrue(pending.Error?.Message);
        empty.IsSuccess.ShouldBeTrue(empty.Error?.Message);
        (await world.CountAsync()).ShouldBe(2);
    }

    private static async Task AssertRefusedAsync(
        JobSpecTestWorld world,
        Guid runId,
        JobSpec spec,
        string path,
        string reason)
    {
        var result = await world.WriteAsync(runId, spec);

        result.IsSuccess.ShouldBeFalse($"{path} {reason}");
        result.Error!.Code.ShouldBe(JobSpecRules.InvalidCode);
        result.Error.Status.ShouldBe(422);
        result.Error.Details!.ShouldContain(detail => detail.Path == path && detail.Reason == reason);
        (await world.CountAsync()).ShouldBe(0);
    }
}
