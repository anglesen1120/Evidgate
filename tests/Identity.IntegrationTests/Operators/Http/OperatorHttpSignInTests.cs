using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Testing;
using Identity.IntegrationTests.Login.Google;
using Microsoft.IdentityModel.Tokens;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>AC1-AC2 over the real Api host: staff sign-in and every token/identity refusal class.</summary>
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
        OperatorHttpTestHost.ShouldBeNoStore(response);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        body.RootElement.EnumerateObject().Select(p => p.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ShouldBe(["absolute_expires_at", "display_id", "idle_expires_at", "signed_in_recently"]);
        body.RootElement.GetProperty("display_id").GetString()
            .ShouldBe((await host.OperatorIdAsync(subject)).ToString("D"));
        body.RootElement.GetProperty("idle_expires_at").GetString().ShouldNotBeNullOrEmpty();
        body.RootElement.GetProperty("absolute_expires_at").GetString().ShouldNotBeNullOrEmpty();
        body.RootElement.GetProperty("signed_in_recently").GetBoolean().ShouldBeTrue("the session just signed in");
    }

    [Theory]
    [InlineData("wrong_issuer", HttpStatusCode.Unauthorized, "token_invalid")]
    [InlineData("wrong_audience", HttpStatusCode.Unauthorized, "token_invalid")]
    [InlineData("wrong_signature", HttpStatusCode.Unauthorized, "token_invalid")]
    [InlineData("expired_token", HttpStatusCode.Unauthorized, "token_invalid")]
    [InlineData("wrong_hd", HttpStatusCode.Forbidden, "forbidden")]
    [InlineData("missing_hd", HttpStatusCode.Forbidden, "forbidden")]
    [InlineData("unknown_subject", HttpStatusCode.Forbidden, "forbidden")]
    [InlineData("disabled_operator", HttpStatusCode.Forbidden, "forbidden")]
    [InlineData("wrong_nonce", HttpStatusCode.Unauthorized, "token_invalid")]
    [InlineData("wrong_state", HttpStatusCode.Unauthorized, "token_invalid")]
    public async Task Refused_sign_in_creates_no_session_row(
        string refusal, HttpStatusCode expectedStatus, string expectedCode)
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

        using var response = await host.CallbackAsync(
            client,
            pending,
            state: refusal == "wrong_state" ? "wrong-state" : null,
            nonce: refusal == "wrong_nonce" ? "wrong-nonce" : null,
            tweak: tweak,
            actorSubject: subject);

        response.StatusCode.ShouldBe(expectedStatus, refusal);
        (await ErrorCodeAsync(response)).ShouldBe(expectedCode, refusal);
        (await host.SessionCountAsync(subject)).ShouldBe(0L, refusal);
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
        (await ErrorCodeAsync(response)).ShouldBe("unavailable");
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
        second.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ErrorCodeAsync(second)).ShouldBe("token_invalid");
        (await host.SessionCountAsync(subject)).ShouldBe(1L);
    }

    private static SigningCredentials WrongSignature(OperatorHttpTestHost host)
    {
        var key = new RsaSecurityKey(RSA.Create(2048)) { KeyId = host.Keys.KeyId };
        return new SigningCredentials(key, SecurityAlgorithms.RsaSha256);
    }

    private static async Task<string> ErrorCodeAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return body.RootElement.GetProperty("error").GetProperty("code").GetString()!;
    }
}
