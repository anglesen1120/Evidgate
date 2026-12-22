using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Identity.Sessions.Http;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>AC3: neither real session value opens anything under the other scheme's cookie name.</summary>
[Trait("Category", "Docker")]
public sealed class OperatorHttpCrossCookieTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string NewSubject() => "operator-" + Guid.CreateVersion7().ToString("N");

    [Fact]
    public async Task Tenant_cookie_under_the_operator_cookie_name_opens_nothing()
    {
        var (org, project) = await fixture.SeedProjectAsync(cancellationToken: Token);
        var now = DateTimeOffset.UtcNow;
        using var host = new OperatorHttpTestHost(
            fixture,
            tenantSurface: true,
            clockStart: now,
            assuranceCheckedOn: DateOnly.FromDateTime(now.UtcDateTime)
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var subject = NewSubject();
        await host.SeedOperatorAsync(subject);
        using var operatorClient = host.CreateOperatorClient();
        using var tenantClient = host.CreateTenantClient();
        var admin = await host.SignInMemberAsync(tenantClient, org, project, "tenant_admin");

        // Positive controls: each real cookie opens its own surface.
        var staff = await host.SignInAsync(operatorClient, subject);
        using (var staffOk = new HttpRequestMessage(HttpMethod.Get, "/internal/operator/session"))
        {
            staffOk.Headers.Add("Cookie", $"{OperatorSessions.CookieName}={staff.SessionCookie}");
            using var response = await operatorClient.SendAsync(staffOk, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using (var tenantOk = await tenantClient.SendAsync(
            OperatorHttpTenantCredentials.Request(HttpMethod.Get, $"/v1/orgs/{org:D}", admin), Token))
        {
            tenantOk.StatusCode.ShouldBe(HttpStatusCode.OK, await tenantOk.Content.ReadAsStringAsync(Token));
        }

        // The real tenant session value under the staff cookie name opens nothing on the operator ingress.
        using (var swapped = new HttpRequestMessage(HttpMethod.Get, "/internal/operator/session"))
        {
            swapped.Headers.Add("Cookie", $"{OperatorSessions.CookieName}={admin.SessionCookie}");
            using var response = await operatorClient.SendAsync(swapped, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await ErrorCodeAsync(response)).ShouldBe("unauthenticated");
        }

        // And the real staff session value under the tenant cookie name opens nothing under /v1.
        using (var swapped = new HttpRequestMessage(HttpMethod.Get, $"/v1/orgs/{org:D}"))
        {
            swapped.Headers.Add("Cookie", $"{SessionCookieNames.Session}={staff.SessionCookie}");
            swapped.Headers.Add("X-Evidgate-Org", org.ToString("D"));
            using var response = await tenantClient.SendAsync(swapped, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await ErrorCodeAsync(response)).ShouldBe("unauthenticated");
        }
    }

    private static async Task<string> ErrorCodeAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return body.RootElement.GetProperty("error").GetProperty("code").GetString()!;
    }
}
