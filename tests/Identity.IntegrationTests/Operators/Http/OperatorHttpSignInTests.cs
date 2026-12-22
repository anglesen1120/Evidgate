using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Identity.Sessions.Http;
using Evidgate.Testing;
using Identity.IntegrationTests.Login.Google;
using Identity.IntegrationTests.Sessions.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.Tokens;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>AC1-AC3 over the real Api host: staff sign-in, every refusal class and the staff-cookie boundary.</summary>
[Trait("Category", "Docker")]
public sealed class OperatorHttpSignInTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string NewSubject() => "operator-" + Guid.CreateVersion7().ToString("N");

    [Fact]
    public async Task Provisioned_operator_signs_in_and_reads_the_three_session_fields()
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();

        var signed = await host.SignInAsync(client, subject);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/operator/session");
        request.Headers.Add("Cookie", $"{OperatorSessions.CookieName}={signed.SessionCookie}");
        using var response = await client.SendAsync(request, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.CacheControl?.NoStore.ShouldBeTrue();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        body.RootElement.EnumerateObject().Select(p => p.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ShouldBe(["absolute_expires_at", "display_id", "idle_expires_at"]);
        body.RootElement.GetProperty("display_id").GetString()
            .ShouldBe((await host.OperatorIdAsync(subject)).ToString("D"));
        body.RootElement.GetProperty("idle_expires_at").GetString().ShouldNotBeNullOrEmpty();
        body.RootElement.GetProperty("absolute_expires_at").GetString().ShouldNotBeNullOrEmpty();
    }

    [Theory]
    [InlineData("wrong_issuer")]
    [InlineData("wrong_audience")]
    [InlineData("wrong_signature")]
    [InlineData("expired_token")]
    [InlineData("wrong_hd")]
    [InlineData("missing_hd")]
    [InlineData("unknown_subject")]
    [InlineData("disabled_operator")]
    [InlineData("wrong_nonce")]
    [InlineData("wrong_state")]
    [InlineData("wrong_pkce_verifier")]
    public async Task Refused_sign_in_creates_no_session_row(string refusal)
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture);
        if (refusal != "unknown_subject")
        {
            await host.SeedOperatorAsync(subject);
        }

        if (refusal == "disabled_operator")
        {
            await host.DisableOperatorAsync(subject);
        }

        using var client = host.CreateOperatorClient();
        var pending = await host.StartAsync(client);

        Action<GoogleTokenSigning, Dictionary<string, object>>? tweak = refusal switch
        {
            "wrong_issuer" => (signing, _) => signing.Issuer = "https://wrong-issuer.example",
            "wrong_audience" => (signing, _) => signing.Audience = "another-operator-client",
            "wrong_signature" => (signing, _) => signing.SigningCredentials = WrongSignature(host),
            "expired_token" => (signing, _) =>
            {
                signing.NotBeforeOffset = TimeSpan.FromMinutes(-10);
                signing.ExpiresOffset = TimeSpan.FromMinutes(-5);
            }
            ,
            "wrong_hd" => (_, claims) => claims["hd"] = "another-workspace.test",
            "missing_hd" => (_, claims) => claims.Remove("hd"),
            _ => null,
        };

        if (refusal == "wrong_pkce_verifier")
        {
            host.TokenResponder = _ => GoogleTestHttpHandler.Json("{\"error\":\"invalid_grant\"}", HttpStatusCode.BadRequest);
        }

        using var response = await host.CallbackAsync(
            client,
            pending,
            state: refusal == "wrong_state" ? "wrong-state" : null,
            nonce: refusal == "wrong_nonce" ? "wrong-nonce" : null,
            tweak: tweak,
            actorSubject: subject);

        response.StatusCode.ShouldNotBe(HttpStatusCode.Found);
        (await host.SessionCountAsync(subject)).ShouldBe(0L);
    }

    [Theory]
    [InlineData("missing", null)]
    [InlineData("old", "2026-01-01")]
    [InlineData("future", "2026-10-26")]
    public async Task Attestation_must_be_present_current_and_not_in_the_future(string kind, string? checkedOn)
    {
        var subject = NewSubject();
        using var host = kind == "missing"
            ? new OperatorHttpTestHost(fixture, includeAssurance: false)
            : new OperatorHttpTestHost(fixture, assuranceCheckedOn: checkedOn);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();
        using var response = await client.GetAsync("/internal/operator/auth/start", Token);
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await host.SessionCountAsync(subject)).ShouldBe(0L);
    }

    [Fact]
    public async Task Missing_operator_connection_setting_answers_service_unavailable()
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture, operatorConnectionString: string.Empty);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();
        using var response = await client.GetAsync("/internal/operator/auth/start", Token);
        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await host.SessionCountAsync(subject)).ShouldBe(0L);
    }

    [Fact]
    public async Task Reused_state_answers_no_second_session()
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();
        var pending = await host.StartAsync(client);

        using var first = await host.CallbackAsync(client, pending, actorSubject: subject);
        first.StatusCode.ShouldBe(HttpStatusCode.Found);
        (await host.SessionCountAsync(subject)).ShouldBe(1L);

        using var second = await host.CallbackAsync(client, pending, actorSubject: subject);
        second.StatusCode.ShouldNotBe(HttpStatusCode.Found);
        (await host.SessionCountAsync(subject)).ShouldBe(1L);
    }

    [Fact]
    public async Task Tenant_session_cookie_and_other_credentials_do_not_open_the_staff_console()
    {
        using var sessionHost = SessionTestHost.Start(fixture);
        using var sessionClient = sessionHost.CreateSessionClient();
        var member = await sessionHost.SignInMemberAsync(sessionClient);

        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();
        var staff = await host.SignInAsync(client, subject);

        using (var request = new HttpRequestMessage(HttpMethod.Get, "/internal/operator/session"))
        {
            request.Headers.Add("Cookie", $"{OperatorSessions.CookieName}={member.SessionCookie}");
            using var response = await client.SendAsync(request, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using (var request = new HttpRequestMessage(HttpMethod.Get, "/internal/operator/session"))
        {
            request.Headers.Add("Cookie", $"{SessionCookieNames.Session}={member.SessionCookie}");
            using var response = await client.SendAsync(request, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        foreach (var (header, value) in new (string, string)[]
        {
            ("Authorization", "Bearer ci-token-not-a-staff-session"),
            ("X-Evidgate-Project", Guid.CreateVersion7().ToString("D")),
            ("X-Evidgate-Billing", "billing:read"),
            ("X-Evidgate-User", member.UserId.ToString("D")),
            ("X-Forwarded-User", "forged-operator"),
        })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/operator/session");
            request.Headers.Add(header, value);
            using var response = await client.SendAsync(request, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using var v1Request = new HttpRequestMessage(HttpMethod.Get, "/v1/me");
        v1Request.Headers.Add("X-Evidgate-Org", member.OrgId.ToString("D"));
        v1Request.Headers.Add("Cookie", $"{OperatorSessions.CookieName}={staff.SessionCookie}");
        using var v1Response = await client.SendAsync(v1Request, Token);
        v1Response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private static SigningCredentials WrongSignature(OperatorHttpTestHost host)
    {
        var key = new RsaSecurityKey(RSA.Create(2048)) { KeyId = host.Keys.KeyId };
        return new SigningCredentials(key, SecurityAlgorithms.RsaSha256);
    }
}
