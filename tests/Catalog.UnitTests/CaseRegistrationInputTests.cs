using System.Text;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Catalog.Application;
using Evidgate.Modules.Catalog.Application.Commands;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Catalog.Domain;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Catalog.UnitTests;

/// <summary>What a registration accepts before it touches the database: the caps, the manifest and the source kind.</summary>
public sealed class CaseRegistrationInputTests
{
    private const string Id = "6f1d3a52-8f0e-4b7a-9a40-0d6d0b1f2a11";

    private static readonly Lazy<ContractSchemaSet> Schemas =
        new(() => ContractSchemaSet.Load(Path.Combine(RepositoryPaths.RepoRoot, "contracts")));

    private static readonly SuiteManifestReader Manifests = new(Schemas);

    private static readonly RegisterCasesCommandValidator Validator = new();

    [Theory]
    [InlineData("a.spec.ts", "import { test } from '@playwright/test';", "playwright", "typescript")]
    [InlineData("a.test.mts", "import { it } from \"vitest\";", "vitest", "typescript")]
    [InlineData("a.test.js", "const { it } = require('@jest/globals');", "jest", "javascript")]
    [InlineData("a.cy.js", "it('x', () => cy.visit('/'));", "cypress", "javascript")]
    [InlineData("a.test.ts", "it('x', () => policy.check());", "jest", "typescript")]
    [InlineData("test_a.py", "import pytest\nimport unittest.mock\n", "pytest", "python")]
    [InlineData("test_a.py", "import unittest\n", "unittest", "python")]
    [InlineData("a.yaml", "evidgate.id: x", "unknown", null)]
    public void SourceKind_PathAndText_DecideFrameworkAndLanguage(string path, string content, string framework, string? language) =>
        SourceKind.Of(path, content).ShouldBe((framework, language));

    [Fact]
    public void Manifest_Valid_ReadsMembersAndEdges()
    {
        var read = Manifests.Read(
            $"version: 1\nsuites:\n  - slug: smoke\n    name: Smoke\n    members:\n      - evidgate.id: {Id}\n        ref: a\n    edges: []\n");

        read.IsSuccess.ShouldBeTrue();
        var suite = read.Value!.ShouldHaveSingleItem();
        (suite.Slug, suite.Name).ShouldBe(("smoke", "Smoke"));
        suite.Members.ShouldHaveSingleItem().CaseAnnotationId.ShouldBe(Guid.Parse(Id));
    }

    [Theory]
    [InlineData("version: 1\nsuites: []\nextra: true\n")]
    [InlineData("version: 2\nsuites: []\n")]
    [InlineData("version: 1\nsuites: &a []\nother: *a\n")]
    [InlineData("version: 1\nversion: 1\nsuites: []\n")]
    [InlineData("version: 1\nsuites: !!seq []\n")]
    [InlineData("version: 1\nsuites: [[[[[[[[[[[[1]]]]]]]]]]]]\n")]
    [InlineData("version: 1\nsuites:\n  - slug: smoke\n    name: n\n    members:\n      - evidgate.id: not-a-uuid\n")]
    [InlineData("{ unclosed")]
    public void Manifest_NotTheClosedShape_IsAClosedRefusal(string yaml)
    {
        var read = Manifests.Read(yaml);

        read.IsSuccess.ShouldBeFalse();
        read.Error!.Status.ShouldBe(422);
    }

    [Fact]
    public void Manifest_TwoSuitesShareASlug_Refused()
    {
        var suite = $"  - slug: smoke\n    name: n\n    members:\n      - evidgate.id: {Id}\n";

        var read = Manifests.Read("version: 1\nsuites:\n" + suite + suite);

        read.Error!.Details!.ShouldHaveSingleItem().Reason.ShouldBe("duplicate");
    }

    [Fact]
    public void Manifest_SlugWithATrailingNewline_Refused()
    {
        var read = Manifests.Read($"version: 1\nsuites:\n  - slug: |\n      smoke\n    name: n\n    members:\n      - evidgate.id: {Id}\n");

        read.Error!.Details!.ShouldHaveSingleItem().Path.ShouldEndWith("/suites/0/slug");
    }

    [Theory]
    [InlineData(7, true)]
    [InlineData(64, true)]
    [InlineData(6, false)]
    [InlineData(65, false)]
    public void CommitSha_LengthCap(int length, bool accepted) =>
        Valid(new(new string('a', length), [new("a.ts", "x")])).ShouldBe(accepted);

    [Theory]
    [InlineData(5000, true)]
    [InlineData(5001, false)]
    public void Files_CountCap(int count, bool accepted) =>
        Valid(new("abcdef1", [.. Enumerable.Range(0, count).Select(i => new RegisterCasesFile($"t/{i}.ts", "x"))])).ShouldBe(accepted);

    [Theory]
    [InlineData(2 * 1024 * 1024, true)]
    [InlineData((2 * 1024 * 1024) + 1, false)]
    public void Content_LengthCap(int length, bool accepted) =>
        Valid(new("abcdef1", [new("a.ts", new string('x', length))])).ShouldBe(accepted);

    [Theory]
    [InlineData(1024 * 1024, true)]
    [InlineData((1024 * 1024) + 1, false)]
    public void Manifest_LengthCap(int length, bool accepted) =>
        Valid(new("abcdef1", [], new string('x', length))).ShouldBe(accepted);

    [Theory]
    [InlineData("../a.ts")]
    [InlineData("/abs/a.ts")]
    [InlineData("a\\b.ts")]
    [InlineData("a\u0001.ts")]
    [InlineData("")]
    public void Path_NotARepositoryPath_Refused(string path) => Valid(new("abcdef1", [new(path, "x")])).ShouldBeFalse();

    [Fact]
    public void Path_SentTwice_Refused() =>
        Valid(new("abcdef1", [new("a.ts", "x"), new("a.ts", "y")])).ShouldBeFalse();

    [Fact]
    public void RequestText_NeverCarriesSource()
    {
        var request = new RegisterCasesRequest("abcdef1", [new("a.ts", "SECRET-SOURCE")], "SECRET-MANIFEST");

        var text = new StringBuilder().Append(request).Append(request.Files![0]).ToString();

        text.ShouldNotContain("SECRET");
    }

    private static bool Valid(RegisterCasesRequest request) =>
        Validator.Validate(new RegisterCasesCommand(Guid.NewGuid(), request)).IsValid;
}
