using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.Modules.Catalog.Application;
using Evidgate.Modules.Catalog.Domain;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Catalog.UnitTests;

/// <summary>
/// The hostile-YAML boundaries of the CI registration manifest and the sidecar reader: a huge scalar or key, an alias
/// bomb, deep nesting, a duplicate key and a second document are closed refusals that never throw or echo the input.
/// </summary>
public sealed class CaseRegistrationYamlSafetyTests
{
    private const string Id = "6f1d3a52-8f0e-4b7a-9a40-0d6d0b1f2a11";

    private static readonly Lazy<ContractSchemaSet> Schemas =
        new(() => ContractSchemaSet.Load(Path.Combine(RepositoryPaths.RepoRoot, "contracts")));

    private static readonly SuiteManifestReader Manifests = new(Schemas);

    private static readonly SidecarManifestReader Sidecars = new(Schemas);

    [Theory]
    [InlineData("version: 1\nsuites: []\nnote: HUGE_SCALAR\n")]
    [InlineData("version: 1\nsuites: []\nHUGE_KEY: 1\n")]
    [InlineData("version: 1\nsuites: []\na: &a [\"x\"]\nb: &b [*a,*a]\nc: &c [*b,*b,*b]\nsuites: [*c]\n")]
    [InlineData("version: 1\nsuites: DEEP\n")]
    [InlineData("version: 1\nversion: 1\nsuites: []\n")]
    [InlineData("version: 1\nsuites: []\n---\nversion: 1\nsuites: []\n")]
    public void Manifest_HostileYaml_Is422NotPlainYaml_WithoutEchoingIt(string template)
    {
        var text = template
            .Replace("HUGE_SCALAR", new string('x', 4097), StringComparison.Ordinal)
            .Replace("HUGE_KEY", new string('k', 4097), StringComparison.Ordinal)
            .Replace("DEEP", string.Concat(Enumerable.Repeat("[", 100)) + string.Concat(Enumerable.Repeat("]", 100)), StringComparison.Ordinal);

        var read = Manifests.Read(text);

        read.IsSuccess.ShouldBeFalse();
        read.Error!.Status.ShouldBe(422);
        var detail = read.Error.Details!.ShouldHaveSingleItem();
        detail.Path.ShouldBe("/suites_manifest");
        detail.Reason.ShouldBe("not_plain_yaml");
        detail.Path!.Length.ShouldBeLessThan(200);
    }

    [Fact]
    public void Manifest_HugeCommentLine_WithinTheOneMiBCap_IsAccepted()
    {
        var read = Manifests.Read(
            $"version: 1\nsuites:\n  - slug: smoke\n    name: Smoke\n    members: []\n# {new string('c', 200_000)}\n");

        read.IsSuccess.ShouldBeTrue();
        read.Value!.ShouldHaveSingleItem().Slug.ShouldBe("smoke");
    }

    [Fact]
    public void Manifest_ControlCharacterInSuiteName_Is422InvalidValue()
    {
        var read = Manifests.Read(
            $"version: 1\nsuites:\n  - slug: smoke\n    name: \"a\u0001b\"\n    members:\n      - evidgate.id: {Id}\n");

        read.IsSuccess.ShouldBeFalse();
        read.Error!.Status.ShouldBe(422);
        read.Error.Details!.ShouldContain(detail =>
            detail.Path == "/suites_manifest/suites/0" && detail.Reason == "invalid_value");
    }

    [Fact]
    public void Sidecar_HugeScalarAndDeepYaml_AreClosedProblems_WithBoundedMessages()
    {
        var hugeScalar = Sidecars.Read(
            "evidgate.cases.yaml", "version: 1\ncases: []\nnote: " + new string('x', 5000) + "\n");
        hugeScalar.Entries.ShouldBeEmpty();
        hugeScalar.Problems.ShouldHaveSingleItem().Message.ShouldContain("longer than 4096");

        var hugeKey = Sidecars.Read(
            "evidgate.cases.yaml", "version: 1\ncases: []\n" + new string('k', 5000) + ": 1\n");
        hugeKey.Entries.ShouldBeEmpty();
        var keyProblem = hugeKey.Problems.ShouldHaveSingleItem();
        keyProblem.Message.Length.ShouldBeLessThan(200);
        keyProblem.Message.ShouldNotContain(new string('k', 500));

        var deep = Sidecars.Read(
            "evidgate.cases.yaml",
            "version: 1\ncases: " + string.Concat(Enumerable.Repeat("[", 20)) + string.Concat(Enumerable.Repeat("]", 20)) + "\n");
        deep.Entries.ShouldBeEmpty();
        deep.Problems.ShouldHaveSingleItem().Message.ShouldContain("too deeply nested");

        var alias = Sidecars.Read(
            "evidgate.cases.yaml", "version: 1\ncases: []\nx: &a [\"x\"]\ny: [*a]\n");
        alias.Entries.ShouldBeEmpty();
        alias.Problems.ShouldHaveSingleItem().Message.ShouldContain("not plain YAML data");
    }
}
