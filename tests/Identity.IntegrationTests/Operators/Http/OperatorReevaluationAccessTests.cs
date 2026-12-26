using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Testing;
using Identity.IntegrationTests.Agents;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// Who may ask for a run to be evaluated again. The run of every request is unknown, so <c>404</c> marks a caller that
/// passed every access rule and reached the run lookup.
/// </summary>
[Trait("Category", "Docker")]
public sealed class OperatorReevaluationAccessTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0)]
    [InlineData(14)]
    public async Task Post_UnknownRun_WithRecentSignIn_Is404(int ageMinutes)
    {
        await using var host = CreateHost();
        using var client = host.CreateOperatorClient();
        var subject = await SeedSubjectAsync(host);
        var signed = await host.SignInAsync(client, subject);
        await OperatorSignInAge.AgeAsync(host, subject, TimeSpan.FromMinutes(ageMinutes));

        using var response = await SendPostAsync(client, signed);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await AgentTestHarness.RefusalAsync(response, Token)).Code.ShouldBe("not_found");
    }

    [Fact]
    public async Task Post_SignInOlderThanFifteenMinutes_Is403SignInRequired()
    {
        await using var host = CreateHost();
        using var client = host.CreateOperatorClient();
        var subject = await SeedSubjectAsync(host);
        var signed = await host.SignInAsync(client, subject);
        await OperatorSignInAge.AgeAsync(host, subject, TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1));

        using var response = await SendPostAsync(client, signed);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await AgentTestHarness.RefusalAsync(response, Token)).Code
            .ShouldBe("sign_in_required");
    }

    [Fact]
    public async Task Post_DisabledOperator_Is401()
    {
        await using var host = CreateHost();
        using var client = host.CreateOperatorClient();
        var subject = await SeedSubjectAsync(host);
        var signed = await host.SignInAsync(client, subject);
        await host.DisableOperatorAsync(subject);

        using var response = await SendPostAsync(client, signed);

        await ShouldBeUnauthenticatedAsync(response);
    }

    // The other customer credentials are refused on every operator route by OperatorHttpCredentialTests.
    [Fact]
    public async Task Post_AgentToken_Is401()
    {
        await using var host = CreateHost();
        using var members = host.CreateTenantClient();
        var (org, project) = await fixture.SeedProjectAsync(cancellationToken: Token);
        var admin = await host.SignInMemberAsync(members, org, project);
        var token = await AgentTokenAsync(host, members, admin, org);
        using var client = host.CreateOperatorClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, Path());
        request.Headers.Add("Authorization", "Bearer " + token);
        request.Content = new StringContent("{}", Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(request, Token);

        await ShouldBeUnauthenticatedAsync(response);
    }

    /// <summary>A live agent token of one identity of the organization, minted through the real routes.</summary>
    private async Task<string> AgentTokenAsync(
        OperatorHttpTestHost host, HttpClient members, TenantSession admin, Guid org)
    {
        var pool = await AgentTestHarness.SeedPoolAsync(fixture, org, Token);
        var body = new JsonObject { ["name"] = "reevaluation-agent", ["pool_id"] = pool.ToString("D") };
        using var create = OperatorHttpTenantCredentials.Request(
            HttpMethod.Post, $"/v1/orgs/{org:D}/service-identities", admin, body.ToJsonString(), mutation: true);
        using var response = await members.SendAsync(create, Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        var created = JsonSerializer.Deserialize<ServiceIdentityCreatedResponse>(text, AgentTestHarness.Json)!;
        using var key = AgentTestHarness.ImportKey(created.Bundle);
        var assertion = AgentTestHarness.SignAssertion(key, created.Id, host.Clock.GetUtcNow());

        return (await AgentTestHarness.TokenAsync(members, assertion, Token)).Token;
    }

    private OperatorHttpTestHost CreateHost() =>
        new(
            fixture,
            assuranceCheckedOn: DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            tenantSurface: true,
            clockStart: DateTimeOffset.UtcNow);

    private static async Task<string> SeedSubjectAsync(OperatorHttpTestHost host)
    {
        var subject = "reevaluation-" + Guid.CreateVersion7().ToString("N");
        await host.SeedOperatorAsync(subject);
        return subject;
    }

    private static string Path() =>
        $"/internal/operator/orgs/{Guid.CreateVersion7():D}/runs/{Guid.CreateVersion7():D}/evaluations";

    private static async Task<HttpResponseMessage> SendPostAsync(HttpClient client, SignedInOperator signed)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Path());
        request.Headers.Add("Cookie", signed.CookieHeader);
        request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
        request.Headers.Add("X-XSRF-TOKEN", signed.XsrfToken);
        request.Content = new StringContent("{}", Encoding.UTF8, "application/json");

        return await client.SendAsync(request, Token);
    }

    private static async Task ShouldBeUnauthenticatedAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await AgentTestHarness.RefusalAsync(response, Token)).Code
            .ShouldBe("unauthenticated");
    }
}
