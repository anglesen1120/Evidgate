using System.Text;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The server's <c>config.v1</c> document builder against the shared parity corpus: its compact output for the fixed
/// ids and options is the committed <c>valid-server-document.json</c> vector byte for byte, that vector validates in
/// Corvus, and a stored option set the schema rejects is a 409 <c>capture_config_invalid</c> refusal.
/// </summary>
public sealed class RunCaptureConfigTests
{
    private static readonly Guid VectorRunId = Guid.Parse("00000000-0000-0000-0000-000000000090");
    private static readonly Guid VectorProjectId = Guid.Parse("00000000-0000-0000-0000-000000000091");

    private static readonly Lazy<string> RepoRoot = new(LocateRepoRoot);

    private static readonly Lazy<ContractSchemaSet> Schemas =
        new(() => ContractSchemaSet.Load(Path.Combine(RepoRoot.Value, "contracts")));

    private static IReadOnlyList<CaptureOptionsKind> VectorOptions =>
    [
        new("trace", true, [new RedactionRule("header", "Authorization"), new RedactionRule("query_param", "resume+token*")], 104857600, false),
        new("video", false, [], null, false),
        new("screenshot", true, [], 10485760, false),
        new("raw_report", true, [], 268435456, false),
        new("dom_snapshot", false, [], null, false),
        new("a11y_snapshot", false, [], null, false),
        new("patch", false, [], null, false),
        new("ui_hierarchy", false, [], null, false),
        new("requirement_document", true, [], 26214400, false),
        new("requirement_image", true, [], 10485760, false),
    ];

    [Fact]
    public void RunCaptureConfig_Vector_IsTheBuildersExactOutputAndValidates()
    {
        var built = RunCaptureConfig.Build(VectorRunId, VectorProjectId, VectorOptions, Schemas.Value);

        built.IsSuccess.ShouldBeTrue(built.Error?.Message);
        var vectorPath = Path.Combine(
            RepoRoot.Value, "fixtures", "contracts", "vectors", "config.v1", "valid-server-document.json");
        var vector = File.ReadAllText(vectorPath);
        built.Value.ShouldBe(vector, "the committed server document is the builder's compact output byte for byte");
        built.Value.Contains("\"resume+token*\"", StringComparison.Ordinal)
            .ShouldBeTrue("the relaxed encoder leaves a pattern's + unescaped");

        var verdict = Schemas.Value.Validate(ContractSchemaKeys.AdapterConfig, Encoding.UTF8.GetBytes(vector));
        verdict.IsValid.ShouldBeTrue(string.Join("; ", verdict.Errors.Select(error => error.Path + ":" + error.Reason)));
    }

    [Fact]
    public void RunCaptureConfig_MoreThanSixtyFourRules_IsCaptureConfigInvalid()
    {
        var many = VectorOptions.Select(option => option.Kind == "trace"
            ? option with
            {
                RedactionRules = [.. Enumerable.Range(1, 65).Select(i => new RedactionRule("header", $"x{i}"))],
            }
            : option).ToList();

        var refused = RunCaptureConfig.Build(VectorRunId, VectorProjectId, many, Schemas.Value);

        refused.IsSuccess.ShouldBeFalse();
        refused.Error!.Code.ShouldBe(ApiErrorCode.CaptureConfigInvalid);
        refused.Error.Status.ShouldBe(409);
        refused.Error.Retryable.ShouldBeFalse();
    }

    private static string LocateRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Evidgate.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Evidgate.slnx not found above the test output directory");
    }
}
