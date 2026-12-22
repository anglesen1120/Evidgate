using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Testing;
using Identity.IntegrationTests.Login.Google;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>AC2: the operator flow sends S256(verifier) at start and the stored verifier at the code exchange.</summary>
[Trait("Category", "Docker")]
public sealed class OperatorHttpPkceTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string NewSubject() => "operator-" + Guid.CreateVersion7().ToString("N");

    private static string IndependentChallenge(string verifier) =>
        WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    [Fact]
    public async Task Start_sends_the_S256_challenge_of_the_verifier_in_the_state_cookie()
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();

        var pending = await host.StartAsync(client);

        pending.CodeChallenge.ShouldBe(IndependentChallenge(pending.Verifier));
    }

    [Fact]
    public async Task Callback_presents_the_state_cookies_verifier_to_the_token_endpoint()
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();
        var pending = await host.StartAsync(client);
        var token = host.MintToken(pending.Nonce, subject);

        var form = new Dictionary<string, string>(StringComparer.Ordinal);
        host.TokenResponder = async request =>
        {
            var body = await request.Content!.ReadAsStringAsync(Token);
            foreach (var pair in QueryHelpers.ParseQuery(body))
            {
                form[pair.Key] = pair.Value.ToString();
            }

            return GoogleTestHttpHandler.Json(OperatorHttpTestHost.TokenBody(token));
        };

        using var response = await host.CallbackAsync(client, pending, token: token);

        response.StatusCode.ShouldBe(HttpStatusCode.Found);
        form["grant_type"].ShouldBe("authorization_code");
        form["code"].ShouldBe("authorization-code");
        form["client_id"].ShouldBe(OperatorHttpTestHost.ClientId);
        form["redirect_uri"].ShouldBe(OperatorHttpTestHost.Origin + "/internal/operator/auth/callback");
        form["code_verifier"].ShouldBe(pending.Verifier);
        (await host.SessionCountAsync(subject)).ShouldBe(1L);
    }

    [Fact]
    public async Task Provider_holding_another_challenge_refuses_and_sets_no_session()
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();
        var pending = await host.StartAsync(client);

        using var response = await host.CallbackAsync(
            client,
            pending,
            codeChallenge: IndependentChallenge(WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32))),
            actorSubject: subject);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ErrorCodeAsync(response)).ShouldBe("token_invalid");
        (await host.SessionCountAsync(subject)).ShouldBe(0L);
        OperatorHttpTestHost.SetCookies(response).ContainsKey(OperatorSessions.CookieName).ShouldBeFalse();
    }

    [Fact]
    public async Task Verifier_replaced_in_the_state_cookie_refuses_and_sets_no_session()
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();
        var pending = await host.StartAsync(client);

        var protector = host.Services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector(OperatorSignIn.StateCookiePurpose);
        var payload = JsonNode.Parse(protector.Unprotect(pending.StateCookie))!.AsObject();
        payload["Verifier"] = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var replaced = protector.Protect(payload.ToJsonString());

        using var response = await host.CallbackAsync(
            client, pending, stateCookie: replaced, actorSubject: subject);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ErrorCodeAsync(response)).ShouldBe("token_invalid");
        (await host.SessionCountAsync(subject)).ShouldBe(0L);
        OperatorHttpTestHost.SetCookies(response).ContainsKey(OperatorSessions.CookieName).ShouldBeFalse();
    }

    private static async Task<string> ErrorCodeAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return body.RootElement.GetProperty("error").GetProperty("code").GetString()!;
    }
}
