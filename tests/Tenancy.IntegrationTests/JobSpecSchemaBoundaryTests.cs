using System.Text;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Bounds the vector corpus does not carry: array and scalar limits, the selector line and column ceiling, the
/// 64 KiB transport cap, free-command names in every object, and schema details that never echo a refused name or value.
/// </summary>
public sealed class JobSpecSchemaBoundaryTests
{
    private static readonly ContractSchemaSet Schemas =
        ContractSchemaSet.Load(Path.Combine(RlsExceptionFile.RepositoryRoot, "contracts"));

    private static readonly Guid RunId = Guid.Parse("018f0000-0000-7000-8000-000000000011");

    private static readonly Guid SuiteRevision = Guid.Parse("018f0000-0000-7000-8000-000000000012");

    private static readonly Guid EnvironmentRevision = Guid.Parse("018f0000-0000-7000-8000-000000000013");

    private static JobSpec Sample() => JobSpecSamples.Valid(RunId, SuiteRevision, EnvironmentRevision);

    [Fact]
    public void Schema_DeclaresThe64KiBCap()
    {
        Schemas.MaxBytes(JobSpecCodec.SchemaKey).ShouldBe(65536L);
    }

    [Fact]
    public void ArrayAndScalarBoundaries_AreRefusedAndTheCeilingIsAccepted()
    {
        var spec = Sample();
        var invalid = new (string Name, JobSpec Spec)[]
        {
            ("execute-empty", spec with { Execute = [] }),
            ("prepare-over-max", spec with
            {
                Prepare = [.. Enumerable.Range(0, 5).Select(_ =>
                    new JobSpecStep<InstallDependenciesParams>("install_dependencies", new InstallDependenciesParams()))],
            }),
            ("execute-over-max", spec with
            {
                Execute = [.. Enumerable.Range(0, 17).Select(index =>
                    new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams([$"tests/t{index}.spec.ts"])))],
            }),
            ("allow-paths-over-max", spec with
            {
                ArtifactPolicy = spec.ArtifactPolicy with { AllowPaths = [.. Enumerable.Range(0, 65).Select(index => $"p{index}")] },
            }),
            ("secret-refs-over-max", spec with
            {
                SecretRefs = [.. Enumerable.Range(0, 65).Select(index => $"secret:REF_{index}")],
            }),
            ("selectors-over-max", spec with
            {
                Execute = [new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams(
                    [.. Enumerable.Range(0, 257).Select(index => $"tests/t{index}.spec.ts")]))],
            }),
            ("selectors-duplicate", spec with
            {
                Execute = [new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams(
                    ["tests/a.spec.ts", "tests/a.spec.ts"]))],
            }),
            ("selector-seven-digit-line", spec with
            {
                Execute = [new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams(
                    ["tests/a.spec.ts:1000000"]))],
            }),
            ("memory-below-min", spec with { Limits = spec.Limits with { MemoryMb = 63 } }),
            ("wall-clock-zero", spec with { Limits = spec.Limits with { WallClockS = 0 } }),
            ("queue-over-max", spec with { QueueTimeoutS = 604801 }),
            ("max-bytes-zero", spec with { ArtifactPolicy = spec.ArtifactPolicy with { MaxBytes = 0 } }),
        };

        foreach (var (name, candidate) in invalid)
        {
            Schemas.Validate(JobSpecCodec.SchemaKey, JobSpecCodec.Canonicalize(candidate)).IsValid
                .ShouldBeFalse(name);
        }

        var ceiling = spec with
        {
            Execute = [new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams(
                ["tests/a.spec.ts:999999:999999"]))],
        };
        Schemas.Validate(JobSpecCodec.SchemaKey, JobSpecCodec.Canonicalize(ceiling)).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void ForbiddenNames_AreRefusedInsideArtifactPolicyAndEveryPhaseParams()
    {
        var canonical = Encoding.UTF8.GetString(JobSpecCodec.Canonicalize(Sample()));
        var forbidden = new[] { "command", "cmd", "shell", "script", "args", "env" };
        foreach (var name in forbidden)
        {
            var atPolicy = JsonNode.Parse(canonical)!.AsObject();
            atPolicy["artifact_policy"]![name] = "x";
            Schemas.Validate(JobSpecCodec.SchemaKey, Encoding.UTF8.GetBytes(atPolicy.ToJsonString())).IsValid
                .ShouldBeFalse($"artifact_policy.{name}");

            foreach (var phase in new[] { "prepare", "execute", "collect", "cleanup" })
            {
                var atParams = JsonNode.Parse(canonical)!.AsObject();
                atParams[phase]![0]!.AsObject()["params"]!.AsObject()[name] = "x";
                Schemas.Validate(JobSpecCodec.SchemaKey, Encoding.UTF8.GetBytes(atParams.ToJsonString())).IsValid
                    .ShouldBeFalse($"{phase}.params.{name}");
            }
        }
    }

    [Fact]
    public void SchemaRefusalDetails_NeverEchoUnknownMemberNamesOrValues()
    {
        const string RootName = "canary-root-9f2c";
        const string ParamName = "canary-param-9f2c";
        const string SelectorValue = "tests/a.spec.ts;canary-selector-9f2c";
        var canonical = Encoding.UTF8.GetString(JobSpecCodec.Canonicalize(Sample()));
        var root = JsonNode.Parse(canonical)!.AsObject();
        root[RootName] = 1;
        root["execute"]![0]!.AsObject()["params"]!.AsObject()[ParamName] = 1;
        root["execute"]![0]!.AsObject()["params"]!.AsObject()["selectors"]![0] = SelectorValue;
        root["artifact_policy"]!.AsObject()["allow_paths"]![0] = "results/canary-path-9f2c;id";

        var verdict = Schemas.Validate(JobSpecCodec.SchemaKey, Encoding.UTF8.GetBytes(root.ToJsonString()));
        verdict.IsValid.ShouldBeFalse();

        var details = JobSpecRules.SchemaDetails(verdict);
        details.ShouldContain(detail => detail.Path == string.Empty && detail.Reason == "additional_properties");
        details.ShouldContain(detail => detail.Path == "/execute/0/params" && detail.Reason == "additional_properties");
        details.ShouldContain(detail => detail.Path == "/execute/0/params/*/0" && detail.Reason == "pattern");
        details.ShouldContain(detail => detail.Path == "/artifact_policy/allow_paths/0" && detail.Reason == "pattern");

        var rendered = string.Join(" ", details.Select(detail => detail.Path + " " + detail.Reason));
        rendered.ShouldNotContain("canary");
    }
}
