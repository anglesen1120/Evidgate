using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Evidgate.Api.OperatorIngress;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Identity.Sessions;
using Evidgate.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>AC4-AC9 over the real Api host: origin enforcement, lifetimes, disable/sign-out and route classification.</summary>
[Trait("Category", "Docker")]
public sealed class OperatorHttpGateTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string NewSubject() => "operator-" + Guid.CreateVersion7().ToString("N");

    [Fact]
    public async Task Other_hosts_and_a_spoofed_forwarded_host_get_404_on_every_operator_route()
    {
        using var host = new OperatorHttpTestHost(fixture);
        using var operatorClient = host.CreateOperatorClient();
        using var wrongHostClient = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://not-the-operator.evidgate.test", UriKind.Absolute),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });

        foreach (var endpoint in OperatorEndpoints(host))
        {
            var path = ResolveRoute(endpoint);
            using var request = new HttpRequestMessage(new HttpMethod(MethodOf(endpoint)), path);
            request.Headers.Add("X-Forwarded-Host", "operator.evidgate.test");
            request.Headers.Add("X-Forwarded-Proto", "https");
            using var response = await wrongHostClient.SendAsync(request, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }

        using var start = await wrongHostClient.GetAsync("/internal/operator/auth/start", Token);
        start.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var callback = await wrongHostClient.GetAsync(
            "/internal/operator/auth/callback?state=x&code=y", Token);
        callback.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Idle_expiry_refuses_and_activity_never_extends_absolute()
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();
        var signed = await host.SignInAsync(client, subject);

        using var before = await SendSessionAsync(client, signed);
        before.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var beforeBody = JsonDocument.Parse(await before.Content.ReadAsStringAsync(Token));
        var absoluteBefore = beforeBody.RootElement.GetProperty("absolute_expires_at").GetDateTimeOffset();

        using var second = await SendSessionAsync(client, signed);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var secondBody = JsonDocument.Parse(await second.Content.ReadAsStringAsync(Token));
        secondBody.RootElement.GetProperty("absolute_expires_at").GetDateTimeOffset().ShouldBe(absoluteBefore);

        await host.ExecuteOwnerSqlAsync(
            """
            update public.platform_operator_session s
               set idle_expires_at = now() - interval '1 second'
              from public.platform_operator o
             where s.operator_id = o.id and o.subject = @subject and s.revoked_at is null
            """,
            ("subject", subject));
        using var expiredIdle = await SendSessionAsync(client, signed);
        expiredIdle.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var absoluteToken = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var secrets = host.Services.GetRequiredService<SessionSecrets>();
        var hash = secrets.HashCurrent(Encoding.ASCII.GetBytes("operator-session:" + absoluteToken)).Hash;
        await host.ExecuteOwnerSqlAsync(
            """
            insert into public.platform_operator_session
                (operator_id, token_hash, idle_expires_at, absolute_expires_at)
            values
                (@operator_id, @hash, now() - interval '2 seconds', now() - interval '1 second')
            """,
            ("operator_id", await host.OperatorIdAsync(subject)),
            ("hash", hash));
        using var expiredAbsolute = await SendSessionAsync(client, new SignedInOperator(absoluteToken, "x", "y"));
        expiredAbsolute.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Disable_between_requests_refuses_the_second_and_ends_every_session()
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture);
        await host.SeedOperatorAsync(subject);
        using var firstClient = host.CreateOperatorClient();
        using var secondClient = host.CreateOperatorClient();
        var first = await host.SignInAsync(firstClient, subject);
        var second = await host.SignInAsync(secondClient, subject);
        (await host.LiveSessionCountAsync(subject)).ShouldBe(2L);

        using var firstOk = await SendSessionAsync(firstClient, first);
        firstOk.StatusCode.ShouldBe(HttpStatusCode.OK);

        await host.DisableOperatorAsync(subject);

        using var firstRefused = await SendSessionAsync(firstClient, first);
        firstRefused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var secondRefused = await SendSessionAsync(secondClient, second);
        secondRefused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await host.LiveSessionCountAsync(subject)).ShouldBe(0L);
    }

    [Fact]
    public async Task Sign_out_revokes_the_row_and_a_replayed_cookie_fails()
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();
        var signed = await host.SignInAsync(client, subject);

        using var signOut = await SendAsync(client, HttpMethod.Post, "/internal/operator/session/sign-out", signed, proof: true);
        signOut.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await host.LiveSessionCountAsync(subject)).ShouldBe(0L);

        using var replay = await SendSessionAsync(client, signed);
        replay.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Sign_out_without_a_valid_proof_or_with_another_sessions_proof_changes_nothing()
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture);
        await host.SeedOperatorAsync(subject);
        using var firstClient = host.CreateOperatorClient();
        using var secondClient = host.CreateOperatorClient();
        var first = await host.SignInAsync(firstClient, subject);
        var second = await host.SignInAsync(secondClient, subject);
        (await host.LiveSessionCountAsync(subject)).ShouldBe(2L);

        using var noProof = await SendAsync(firstClient, HttpMethod.Post, "/internal/operator/session/sign-out", first, proof: false);
        noProof.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(noProof)).ShouldBe("csrf_failed");
        (await host.LiveSessionCountAsync(subject)).ShouldBe(2L);

        var mixedCookie = $"{OperatorSessions.CookieName}={first.SessionCookie}; "
            + $"XSRF-TOKEN={second.XsrfToken}; __Host-evidgate_af={second.AntiforgeryCookie}";
        using var mixed = new HttpRequestMessage(HttpMethod.Post, "/internal/operator/session/sign-out");
        mixed.Headers.Add("Cookie", mixedCookie);
        mixed.Headers.Add("Origin", OperatorHttpTestHost.Origin);
        mixed.Headers.Add("X-XSRF-TOKEN", second.XsrfToken);
        using var mixedResponse = await firstClient.SendAsync(mixed, Token);
        mixedResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(mixedResponse)).ShouldBe("csrf_failed");
        (await host.LiveSessionCountAsync(subject)).ShouldBe(2L);

        using var valid = await SendAsync(firstClient, HttpMethod.Post, "/internal/operator/session/sign-out", first, proof: true);
        valid.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await host.LiveSessionCountAsync(subject)).ShouldBe(1L);
        using var firstAfter = await SendSessionAsync(firstClient, first);
        firstAfter.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var secondAfter = await SendSessionAsync(secondClient, second);
        secondAfter.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Every_operator_route_has_a_class_and_every_non_session_class_is_refused_without_changes()
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();
        var signed = await host.SignInAsync(client, subject);
        var auditBefore = await host.AuditCountAsync(subject);
        var sessionBefore = await host.SessionCountAsync(subject);

        var endpoints = OperatorEndpoints(host).ToArray();
        endpoints.ShouldNotBeEmpty();

        foreach (var endpoint in endpoints)
        {
            var path = ResolveRoute(endpoint);
            var metadata = endpoint.Metadata.GetMetadata<OperatorAccessMetadata>();
            metadata.ShouldNotBeNull($"operator route {path} declares no access class");
            var expectsAnonymous = path.EndsWith("/auth/start", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith("/auth/callback", StringComparison.OrdinalIgnoreCase);
            metadata.AnonymousEntry.ShouldBe(expectsAnonymous, path);
            var expectedAccess = ExpectedAccess(path);
            expectedAccess.ShouldNotBeNull($"operator route {path} is not in the route classification table");
            metadata.Access.ShouldBe(expectedAccess.Value, path);
            if (metadata.Access == OperatorAccess.Session)
            {
                continue;
            }

            using var request = new HttpRequestMessage(new HttpMethod(MethodOf(endpoint)), path);
            AddProof(request, signed, proof: true);
            using var response = await client.SendAsync(request, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{MethodOf(endpoint)} {path} ({metadata.Access})");
            (await ErrorCodeAsync(response)).ShouldBe("forbidden");
        }

        (await host.AuditCountAsync(subject)).ShouldBe(auditBefore);
        (await host.SessionCountAsync(subject)).ShouldBe(sessionBefore);
    }

    [Fact]
    public async Task Two_concurrent_callbacks_with_the_same_state_create_one_session()
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();
        var pending = await host.StartAsync(client);

        var first = host.CallbackAsync(client, pending, actorSubject: subject);
        var second = host.CallbackAsync(client, pending, actorSubject: subject);
        var responses = await Task.WhenAll(first, second);
        try
        {
            responses.Count(response => response.StatusCode == HttpStatusCode.Found).ShouldBe(1);
            (await host.SessionCountAsync(subject)).ShouldBe(1L);
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    private static IEnumerable<RouteEndpoint> OperatorEndpoints(OperatorHttpTestHost host) =>
        host.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?
                .TrimStart('/')
                .StartsWith("internal/operator", StringComparison.OrdinalIgnoreCase) == true);

    private static OperatorAccess? ExpectedAccess(string path) => path switch
    {
        _ when path.EndsWith("/session", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/session/sign-out", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/auth/start", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/auth/callback", StringComparison.OrdinalIgnoreCase) => OperatorAccess.Session,
        _ when path.Contains("/invoice-worksheet", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/quota-raise", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/statements", StringComparison.OrdinalIgnoreCase) => OperatorAccess.Billing,
        _ when path.EndsWith("/healing/switch", StringComparison.OrdinalIgnoreCase) => OperatorAccess.PlatformCommand,
        _ when path.Contains("/dead-letter", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/usage-ledger", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/usage-reconciliation", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/cost", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/webhook-deliveries", StringComparison.OrdinalIgnoreCase) => OperatorAccess.TenantScoped,
        _ => null,
    };

    private static string MethodOf(RouteEndpoint endpoint)
    {
        var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
        return methods is { Count: > 0 } ? methods[0] : "GET";
    }

    private static string ResolveRoute(RouteEndpoint endpoint)
    {
        var raw = endpoint.RoutePattern.RawText ?? string.Empty;
        var path = "/" + raw.TrimStart('/');
        return Regex.Replace(path, @"\{[^}]+\}", Guid.CreateVersion7().ToString("D"));
    }

    private static Task<HttpResponseMessage> SendSessionAsync(HttpClient client, SignedInOperator signed) =>
        SendAsync(client, HttpMethod.Get, "/internal/operator/session", signed, proof: false);

    private static Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, SignedInOperator signed, bool proof)
    {
        var request = new HttpRequestMessage(method, path);
        AddProof(request, signed, proof);
        return client.SendAsync(request, Token);
    }

    private static void AddProof(HttpRequestMessage request, SignedInOperator signed, bool proof)
    {
        if (proof)
        {
            request.Headers.Add("Cookie", signed.CookieHeader);
            request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
            request.Headers.Add("X-XSRF-TOKEN", signed.XsrfToken);
        }
        else
        {
            request.Headers.Add("Cookie", $"{OperatorSessions.CookieName}={signed.SessionCookie}");
        }
    }

    private static async Task<string> ErrorCodeAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return body.RootElement.GetProperty("error").GetProperty("code").GetString()!;
    }
}
