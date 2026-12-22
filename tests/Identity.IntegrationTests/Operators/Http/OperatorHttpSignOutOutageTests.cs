using System.Net;
using System.Text.Json;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>The staff sign-out answers 503 and keeps the session when the store cannot revoke the row.</summary>
[Trait("Category", "Docker")]
public sealed class OperatorHttpSignOutOutageTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sign_out_store_failure_answers_503_keeps_the_session_and_sets_no_deleting_cookie()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        var subject = "operator-" + Guid.CreateVersion7().ToString("N");
        using var host = new OperatorHttpTestHost(dedicated);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();
        var signed = await host.SignInAsync(client, subject);

        await host.ExecuteOwnerSqlAsync(
            "revoke execute on function evidgate.operator_session_sign_out(bytea[]) from evidgate_operator_auth");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/internal/operator/session/sign-out");
        request.Headers.Add("Cookie", signed.CookieHeader);
        request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
        request.Headers.Add("X-XSRF-TOKEN", signed.XsrfToken);
        using var response = await client.SendAsync(request, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        using (var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token)))
        {
            var error = body.RootElement.GetProperty("error");
            error.GetProperty("code").GetString().ShouldBe("unavailable");
            error.GetProperty("retryable").GetBoolean().ShouldBeTrue();
        }

        (await host.LiveSessionCountAsync(subject)).ShouldBe(1L);
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            cookies.ShouldNotContain(
                cookie => cookie.StartsWith(OperatorSessions.CookieName + "=", StringComparison.Ordinal));
            cookies.ShouldNotContain(cookie => cookie.StartsWith("XSRF-TOKEN=", StringComparison.Ordinal));
        }
    }
}
