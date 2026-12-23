using System.Net;
using System.Net.Http;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// AC1/AC7 on a signed-in route: a body of exactly the 1 MiB host limit is admitted and one byte more is refused
/// 413 with the standard envelope before the body reaches the handler, naming no tenant id or client address.
/// </summary>
[Trait("Category", "Docker")]
public sealed class IngressBodyLimitTests(PostgresTenancyFixture fixture)
{
    private const int HostJsonBytes = 1024 * 1024;

    [Fact]
    public async Task SignedIn_Body_At_The_Host_Limit_Is_Admitted_And_One_Byte_More_Is_413_Without_Ids()
    {
        await using var scene = await IngressAbuseScene.StartAsync(fixture, new IngressBudgets());
        var org = await scene.CreateOrgAsync();

        var slug = Unique.Slug("boundary");
        var json = $"{{\"name\":\"Boundary\",\"slug\":\"{slug}\"}}";
        var exact = new string(' ', HostJsonBytes - json.Length) + json;

        var admitted = await scene.Anonymous.SendRawAsync(
            HttpMethod.Post,
            $"/v1/orgs/{org.Id}/projects",
            IngressAbuseScene.Member(org.Owner, org.Id),
            exact,
            RegistryApi.NewKey());
        admitted.Status.ShouldBe(HttpStatusCode.Created, admitted.Body.GetRawText());

        var over = await scene.Anonymous.SendRawAsync(
            HttpMethod.Post,
            $"/v1/orgs/{org.Id}/projects",
            IngressAbuseScene.Member(org.Owner, org.Id),
            " " + exact,
            RegistryApi.NewKey());
        over.Status.ShouldBe(HttpStatusCode.RequestEntityTooLarge, over.Body.GetRawText());
        over.ErrorCode.ShouldBe("payload_too_large");
        over.Headers.TryGetValues("Retry-After", out _).ShouldBeFalse();

        var body = over.Body.GetRawText();
        foreach (var secret in scene.Forbidden(org.Id, org.Owner, org.Projects[0]))
        {
            body.ShouldNotContain(secret, Case.Insensitive);
        }

        var requestId = over.Headers.GetValues("X-Request-Id").Single();
        over.Body.GetProperty("error").GetProperty("request_id").GetString().ShouldBe(requestId);

        // The refused create wrote no project.
        var list = await scene.ListProjectsAsync(org.Id, org.Owner);
        list.Status.ShouldBe(HttpStatusCode.OK, list.Body.GetRawText());
        list.Body.GetProperty("items").GetArrayLength().ShouldBe(2);
    }
}
