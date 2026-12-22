using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Identity.Sessions.Http;
using Evidgate.Testing;
using Identity.IntegrationTests.Sessions.Http;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>AC3: real tenant, project-API and CI credentials open their own routes and none of the operator routes.</summary>
[Trait("Category", "Docker")]
public sealed class OperatorHttpCredentialTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string NewSubject() => "operator-" + Guid.CreateVersion7().ToString("N");

    [Fact]
    public async Task Real_tenant_credentials_and_forged_headers_do_not_open_the_staff_console()
    {
        var (org, project) = await fixture.SeedProjectAsync(cancellationToken: Token);
        var subject = NewSubject();
        // The token resolver compares expiry with the database's real clock, so this host runs on real time.
        var now = DateTimeOffset.UtcNow;
        using var host = new OperatorHttpTestHost(
            fixture,
            tenantSurface: true,
            clockStart: now,
            assuranceCheckedOn: DateOnly.FromDateTime(now.UtcDateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        await host.SeedOperatorAsync(subject);
        using var operatorClient = host.CreateOperatorClient();
        var staff = await host.SignInAsync(operatorClient, subject);
        using var tenantClient = host.CreateTenantClient();
        var admin = await host.SignInMemberAsync(tenantClient, org, project, "tenant_admin");

        // Positive control: the staff session reads its own operator route.
        using (var staffOk = await SendSessionAsync(operatorClient, staff))
        {
            staffOk.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Positive controls: the real tenant session opens its own /v1 route (and a tenant transaction),
        // the minted API token resolves as active, and the CI token authenticates on its own /v1 route.
        using (var tenantOk = await tenantClient.SendAsync(
            OperatorHttpTenantCredentials.Request(HttpMethod.Get, $"/v1/orgs/{org:D}", admin), Token))
        {
            tenantOk.StatusCode.ShouldBe(
                HttpStatusCode.OK, await tenantOk.Content.ReadAsStringAsync(Token));
        }

        host.TenantScopes.Opens.ShouldBeGreaterThan(0, "the tenant positive control must open a tenant transaction");

        var credentials = await OperatorHttpTenantCredentials.MintAsync(
            tenantClient, admin, host.Clock.GetUtcNow().AddDays(180));

        await using (var command = fixture.AppDataSource.CreateCommand(
            "select status from evidgate_resolve.resolve_api_token(@prefix)"))
        {
            command.Parameters.AddWithValue("prefix", credentials.ApiTokenPrefix);
            (await command.ExecuteScalarAsync(Token) as string).ShouldBe("active");
        }

        var manifest = new ServedRoute("POST", "/v1/projects/{p}/manifests", "run:create");
        using (var ciOk = await RouteProbe.SendAsync(
            tenantClient,
            RouteRequests.Build(manifest, RouteRequestContext.Fresh(org, project)) with { Bearer = credentials.CiToken },
            Token))
        {
            ciOk.StatusCode.ShouldNotBe(HttpStatusCode.Unauthorized, "the minted ci_producer JWT must authenticate");
            ciOk.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden, "run:create is in the ci_producer set");
            ((int)ciOk.StatusCode).ShouldBeLessThan(500);
        }

        // Refusal loop: every non-anonymous operator route refuses all three real credential classes.
        var scopesBefore = host.TenantScopes.Opens;
        var auditBefore = await host.AuditCountAsync(subject);
        var sessionBefore = await host.SessionCountAsync(subject);
        var refused = 0;
        foreach (var endpoint in OperatorHttpRoutes.Discover(host).Where(endpoint => !OperatorHttpRoutes.IsAnonymous(endpoint)))
        {
            var method = new HttpMethod(OperatorHttpRoutes.MethodOf(endpoint));
            var path = OperatorHttpRoutes.PathOf(endpoint);

            await AssertRefusedAsync(
                operatorClient, method, path, "tenant session",
                request =>
                {
                    request.Headers.Add("Cookie", SessionCookieNames.Session + "=" + admin.SessionCookie);
                    request.Headers.Add("X-Evidgate-Org", org.ToString("D"));
                });
            await AssertRefusedAsync(
                operatorClient, method, path, "ci_producer token",
                request => request.Headers.Add("Authorization", "Bearer " + credentials.CiToken));
            await AssertRefusedAsync(
                operatorClient, method, path, "project API token",
                request => request.Headers.Add("Authorization", "Bearer " + credentials.ApiToken));
            refused++;
        }

        refused.ShouldBeGreaterThan(0);
        host.TenantScopes.Opens.ShouldBe(scopesBefore, "refused operator requests must open no tenant transaction");
        (await host.AuditCountAsync(subject)).ShouldBe(auditBefore);
        (await host.SessionCountAsync(subject)).ShouldBe(sessionBefore);

        // The staff token presented under the tenant cookie name opens nothing on /v1.
        using (var crossed = new HttpRequestMessage(HttpMethod.Get, $"/v1/orgs/{org:D}"))
        {
            crossed.Headers.Add("Cookie", SessionCookieNames.Session + "=" + staff.SessionCookie);
            crossed.Headers.Add("X-Evidgate-Org", org.ToString("D"));
            using var crossedResponse = await tenantClient.SendAsync(crossed, Token);
            crossedResponse.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await ErrorCodeAsync(crossedResponse)).ShouldBe("unauthenticated");
        }

        // Forged identity headers on the operator ingress are still anonymous.
        foreach (var (header, value) in new (string, string)[]
        {
            ("X-Evidgate-Org", org.ToString("D")),
            ("X-Evidgate-Project", project.ToString("D")),
            ("X-Evidgate-User", admin.UserId.ToString("D")),
            ("X-Forwarded-User", "forged-operator"),
        })
        {
            await AssertRefusedAsync(
                operatorClient, HttpMethod.Get, "/internal/operator/session", $"forged {header}",
                request => request.Headers.Add(header, value));
        }
    }

    private static async Task AssertRefusedAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string credential,
        Action<HttpRequestMessage> addCredential)
    {
        using var request = new HttpRequestMessage(method, path);
        addCredential(request);
        using var response = await client.SendAsync(request, Token);
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"{credential} on {method} {path}");
        (await ErrorCodeAsync(response)).ShouldBe("unauthenticated", $"{credential} on {method} {path}");
    }

    private static async Task<HttpResponseMessage> SendSessionAsync(HttpClient client, SignedInOperator signed)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/operator/session");
        request.Headers.Add("Cookie", $"{OperatorSessions.CookieName}={signed.SessionCookie}");
        return await client.SendAsync(request, Token);
    }

    private static async Task<string> ErrorCodeAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return body.RootElement.GetProperty("error").GetProperty("code").GetString()!;
    }
}
