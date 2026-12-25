using System.Net;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Coordinator condition: each role holding <c>hosted_run:create</c> can, with a cookie session, upload the
/// manifest the request names and then create the hosted run. If a role cannot upload, this test surfaces it.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedRunRoleUploadTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    [Theory]
    [InlineData("qa_engineer")]
    [InlineData("test_maintainer")]
    [InlineData("tenant_admin")]
    public async Task HostedRun_RoleHoldingPermission_UploadsManifestAndCreatesHostedRun(string roleCode)
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var user = await RegistryApi.AddMemberAsync(fixture, hosted.Database, hosted.Org, roleCode);
        var caller = TenancyApiFactory.Resolved(user: user, orgHeader: hosted.Org);
        var manifest = RunCreationTests.Manifest(
            hosted.World.SuiteRevision, [hosted.World.Cases[0]], variants: 1, shards: 1);
        manifest["environment_revision_id"] = hosted.World.EnvironmentRevision.ToString();

        var manifestId = await RunCreationTests.UploadAsync(hosted.Client, caller, hosted.Project, manifest);
        var body = hosted.Body();
        body["manifest_id"] = manifestId.ToString();
        var created = await HostedRunWorld.PostAsync(hosted, body, caller: caller);

        created.Status.ShouldBe(HttpStatusCode.Created, created.Body.GetRawText());
        created.Text("state").ShouldBe("queued");
    }
}
