using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed class AuthoringScriptRevisionUnitTests
{
    private const string GoldenContent = "// evidgate.script: x\nconst café = 1;\n";
    private const string GoldenHash = "sha256:85e4ee3496a45e231e85c8c121b3441b7b417b857f50567ab6baafe9e36ecbd0";
    private const string RevisionHash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly Guid OrgId = Guid.Parse("00000000-0000-7000-8000-000000000009");
    private static readonly Guid ProjectId = Guid.Parse("00000000-0000-7000-8000-000000000001");
    private static readonly Guid CaseId = Guid.Parse("0198a000-0000-7000-8000-000000000002");

    [Fact]
    public void ContentHashOf_MatchesTheUtf8Digest_AndDeriveCarriesTheSameHash()
    {
        GeneratedScriptIdentityRules.ContentHashOf(GoldenContent).ShouldBe(GoldenHash);
        GeneratedScriptIdentityRules.ContentHashOf("const café = 1;").ShouldNotBe(GoldenHash);

        var identity = GeneratedScriptIdentityRules.Derive(OrgId, ProjectId, CaseId, 1, "staging", RevisionHash, GoldenContent);

        identity.ContentHash.ShouldBe(GoldenHash);
    }

    [Fact]
    public void ContentHashOf_MatchesTheSharedScriptContentHashCases()
    {
        var path = Path.Combine(RlsExceptionFile.RepositoryRoot, "contracts", "healing", "fixtures", "script-content-hash.v1.json");
        using var fixture = JsonDocument.Parse(File.ReadAllText(path));
        var cases = fixture.RootElement.GetProperty("cases").EnumerateArray().ToList();

        cases.ShouldNotBeEmpty();
        foreach (var item in cases)
        {
            var content = item.GetProperty("content").GetString() ?? string.Empty;

            GeneratedScriptIdentityRules.ContentHashOf(content)
                .ShouldBe(item.GetProperty("content_hash").GetString(), item.GetProperty("name").GetString());
        }
    }

    [Fact]
    public void ContentHashOf_NullContent_IsRejected()
    {
        Should.Throw<ArgumentNullException>(() => GeneratedScriptIdentityRules.ContentHashOf(null!));
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("\"1\"", 1)]
    [InlineData("W/\"7\"", 7)]
    [InlineData(" \"12\" ", 12)]
    public void IfMatchVersion_AcceptsTheEtagsTheEndpointsIssue(string raw, int expected)
    {
        var error = AuthoringRequestScope.IfMatchVersion(raw, out var version);

        error.ShouldBeNull();
        version.ShouldBe(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void IfMatchVersion_MissingHeader_IsRequired(string? raw)
    {
        var error = AuthoringRequestScope.IfMatchVersion(raw, out var version);

        error.ShouldNotBeNull();
        version.ShouldBe(0);
        error.Code.ShouldBe(ApiErrorCode.RequestInvalid);
        error.Details.ShouldHaveSingleItem().Path.ShouldBe("/If-Match");
        error.Details.ShouldHaveSingleItem().Reason.ShouldBe("required");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("1.5")]
    [InlineData("1 2")]
    public void IfMatchVersion_MalformedHeader_IsInvalid(string raw)
    {
        var error = AuthoringRequestScope.IfMatchVersion(raw, out var version);

        error.ShouldNotBeNull();
        version.ShouldBe(0);
        error.Code.ShouldBe(ApiErrorCode.RequestInvalid);
        error.Details.ShouldHaveSingleItem().Path.ShouldBe("/If-Match");
        error.Details.ShouldHaveSingleItem().Reason.ShouldBe("invalid");
    }
}
