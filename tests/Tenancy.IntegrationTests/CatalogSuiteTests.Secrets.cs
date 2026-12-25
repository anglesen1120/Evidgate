// The secret-shape rule on the suite and environment-requirements write paths: a token inside a URL path or warm-up
// path and a secret-shaped fixture name or slug are refused, while paths, git ids and names stay accepted.
#pragma warning disable CA1861
using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class CatalogSuiteTests
{
    private const string SuiteSecretSlug = "0123456789abcdef0123456789abcdef";
    private const string SuiteGitHubToken = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789";
    private const string SuiteGitHex40 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Theory]
    [InlineData("base_urls")]
    [InlineData("warm_up")]
    [InlineData("dependency_versions")]
    [InlineData("fixtures")]
    public async Task Revision_EnvironmentRequirementWithASecret_422VariantNotSecretFree_WithPointer(string field)
    {
        await using var world = await StartAsync();
        object environment = field switch
        {
            "base_urls" => new { base_urls = new { web = "https://staging.example.com/" + SuiteGitHubToken } },
            "warm_up" => new { warm_up = new { path = "/" + SuiteGitHubToken } },
            "dependency_versions" => new { dependency_versions = new { svc = "prefix-" + SuiteGitHubToken } },
            _ => new { fixtures = new[] { new { name = SuiteSecretSlug, revision = 1 } } },
        };
        var expectedPath = field switch
        {
            "base_urls" => "/environment_requirements/base_urls/#1",
            "warm_up" => "/environment_requirements/warm_up/path",
            "dependency_versions" => "/environment_requirements/dependency_versions/#1",
            _ => "/environment_requirements/fixtures/0/name",
        };

        var answer = await CreateRevisionAsync(world, new { environment_requirements = environment });

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("variant_not_secret_free");
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == expectedPath && detail.GetProperty("reason").GetString() == "secret_value");
        answer.Body.GetRawText().ShouldNotContain(SuiteGitHubToken, Case.Insensitive);
        answer.Body.GetRawText().ShouldNotContain(SuiteSecretSlug, Case.Insensitive);
        (await _fixture.ScalarAsync<long>(world.Database, $"select count(*) from public.suite_revision where org_id = '{world.Org}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Revision_EnvironmentRequirementsWithCleanPathsAndGitIds_201()
    {
        await using var world = await StartAsync();

        var answer = await CreateRevisionAsync(world, new
        {
            environment_requirements = new
            {
                base_urls = new { web = "https://staging.example.com/tests/" + SuiteGitHex40 },
                dependency_versions = new { svc = "1.2.3" },
                warm_up = new { path = "/healthz" },
                secrets = new[] { "API_TOKEN" },
            },
        });

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        (await _fixture.ScalarAsync<long>(world.Database, $"select count(*) from public.suite_revision where org_id = '{world.Org}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Suite_WithASecretShapedSlug_422SecretValueRejected_StoresNothing()
    {
        await using var world = await StartAsync();
        var before = await _fixture.ScalarAsync<long>(world.Database, $"select count(*) from public.suite where org_id = '{world.Org}'");

        var answer = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project}/suites",
            world.Admin,
            new { name = "Smoke", slug = SuiteSecretSlug },
            NewKey());

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("secret_value_rejected");
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/slug" && detail.GetProperty("reason").GetString() == "secret_value");
        answer.Body.GetRawText().ShouldNotContain(SuiteSecretSlug, Case.Insensitive);
        (await _fixture.ScalarAsync<long>(world.Database, $"select count(*) from public.suite where org_id = '{world.Org}'")).ShouldBe(before);
    }
}
