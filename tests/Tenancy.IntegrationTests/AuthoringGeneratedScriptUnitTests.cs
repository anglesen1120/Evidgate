using Evidgate.Modules.Authoring.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed class AuthoringGeneratedScriptUnitTests
{
    private static readonly Guid OrgId = Guid.Parse("00000000-0000-7000-8000-000000000009");
    private static readonly Guid ProjectId = Guid.Parse("00000000-0000-7000-8000-000000000001");
    private static readonly Guid CaseId = Guid.Parse("0198a000-0000-7000-8000-000000000002");
    private const string RevisionHash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Body = "import { expect, test } from '@playwright/test';\n";

    [Fact]
    public void Derive_MatchesTheGoldenVector()
    {
        var content = "// evidgate.script: 713233ce-1ddb-82e0-a9ec-1ddd1af577f2\n" + Body;

        var identity = GeneratedScriptIdentityRules.Derive(OrgId, ProjectId, CaseId, 3, "staging", RevisionHash, content);

        identity.ScriptId.ShouldBe(Guid.Parse("713233ce-1ddb-82e0-a9ec-1ddd1af577f2"));
        identity.Fingerprint.ShouldBe("713233ce1ddb92e0a9ec1ddd1af577f2ea64a13bd8ff898de27219177f79b8a4");
        GeneratedScriptIdentityRules.HasMatchingMarker(content, identity.ScriptId).ShouldBeTrue();
        GeneratedScriptIdentityRules.HasMatchingMarker(content.Replace("713233ce", "713233cf", StringComparison.Ordinal), identity.ScriptId).ShouldBeFalse();
    }

    [Fact]
    public void Derive_SeparatesTheSameContentAcrossOrganizations()
    {
        var content = "// evidgate.script: x\n" + Body;
        var otherOrg = Guid.Parse("00000000-0000-7000-8000-00000000000a");

        var first = GeneratedScriptIdentityRules.Derive(OrgId, ProjectId, CaseId, 3, "staging", RevisionHash, content);
        var second = GeneratedScriptIdentityRules.Derive(otherOrg, ProjectId, CaseId, 3, "staging", RevisionHash, content);

        second.ScriptId.ShouldNotBe(first.ScriptId);
        second.Fingerprint.ShouldNotBe(first.Fingerprint);
        second.ContentHash.ShouldBe(first.ContentHash);
    }

    [Theory]
    [InlineData("loopback", "http://localhost:3000", true)]
    [InlineData("loopback-literal", "http://127.0.0.1:8080", true)]
    [InlineData("public-https", "https://staging.example.com", true)]
    [InlineData("private-literal", "https://10.0.0.5", true)]
    [InlineData("http-public", "http://staging.example.com", false)]
    [InlineData("metadata-v4", "http://169.254.169.254/", false)]
    [InlineData("metadata-numeric", "http://2852039166/", false)]
    [InlineData("metadata-v6", "http://[fd00:ec2::254]/", false)]
    [InlineData("metadata-name", "https://metadata.google.internal/", false)]
    [InlineData("unspecified", "http://0.0.0.0/", false)]
    public void Resolve_JudgesHostClassAndScheme(string name, string url, bool accepted)
    {
        var urls = new Dictionary<string, string>(StringComparer.Ordinal) { ["web"] = url };

        var (resolution, refusal) = ScriptEnvironmentPolicy.Resolve("staging", RevisionHash, urls);

        if (accepted)
        {
            resolution.ShouldNotBeNull(name);
            resolution!.BaseUrl.ShouldBe(url);
            refusal.ShouldBeNull();
        }
        else
        {
            resolution.ShouldBeNull(name);
            refusal.ShouldBe(ScriptEnvironmentPolicy.NotApproved, name);
        }
    }

    [Fact]
    public void Resolve_KeepsTheBracketsOfAnIpv6LiteralInTheAllowedOrigin()
    {
        var urls = new Dictionary<string, string>(StringComparer.Ordinal) { ["web"] = "http://[::1]:4200/app" };

        var (resolution, _) = ScriptEnvironmentPolicy.Resolve("staging", RevisionHash, urls);

        resolution.ShouldNotBeNull().AllowedOrigins.ShouldBe(["http://[::1]:4200"]);
    }

    [Fact]
    public void Resolve_RefusesMixedHostClassesAndSchemesAndChoosesWebOverTheOnlyEntry()
    {
        var mixedClass = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["web"] = "https://staging.example.com",
            ["api"] = "https://10.0.0.5",
        };
        ScriptEnvironmentPolicy.Resolve("staging", RevisionHash, mixedClass).Refusal.ShouldBe(ScriptEnvironmentPolicy.NotApproved);

        var mixedScheme = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["web"] = "https://localhost:3000",
            ["api"] = "http://localhost:3001",
        };
        ScriptEnvironmentPolicy.Resolve("staging", RevisionHash, mixedScheme).Refusal.ShouldBe(ScriptEnvironmentPolicy.NotApproved);

        var twoWithoutWeb = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["api"] = "https://staging.example.com",
            ["admin"] = "https://staging.example.com",
        };
        ScriptEnvironmentPolicy.Resolve("staging", RevisionHash, twoWithoutWeb).Refusal.ShouldBe(ScriptEnvironmentPolicy.NotApproved);

        var only = new Dictionary<string, string>(StringComparer.Ordinal) { ["api"] = "https://staging.example.com" };
        ScriptEnvironmentPolicy.Resolve("staging", RevisionHash, only).Resolution!.BaseUrl.ShouldBe("https://staging.example.com");

        var invalid = new Dictionary<string, string>(StringComparer.Ordinal) { ["web"] = "not a url" };
        ScriptEnvironmentPolicy.Resolve("staging", RevisionHash, invalid).Refusal.ShouldBe(ScriptEnvironmentPolicy.InvalidUrl);
    }
}
