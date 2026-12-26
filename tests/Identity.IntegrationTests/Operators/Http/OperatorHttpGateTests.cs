using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.Api.OperatorIngress;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Identity.Sessions;
using Evidgate.Modules.Identity.Sessions.Http;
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

        foreach (var endpoint in OperatorHttpRoutes.Discover(host))
        {
            var path = OperatorHttpRoutes.PathOf(endpoint);
            using var request = new HttpRequestMessage(new HttpMethod(OperatorHttpRoutes.MethodOf(endpoint)), path);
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
        (await ErrorCodeAsync(expiredIdle)).ShouldBe("unauthenticated");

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
            ("operator_id", (object)await host.OperatorIdAsync(subject)),
            ("hash", hash));
        using var expiredAbsolute = await SendSessionAsync(client, new SignedInOperator(absoluteToken, "x", "y"));
        expiredAbsolute.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ErrorCodeAsync(expiredAbsolute)).ShouldBe("unauthenticated");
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
        (await ErrorCodeAsync(firstRefused)).ShouldBe("unauthenticated");
        using var secondRefused = await SendSessionAsync(secondClient, second);
        secondRefused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ErrorCodeAsync(secondRefused)).ShouldBe("unauthenticated");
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

        // A stale tenant cookie rides along and must not turn the operator sign-out into a tenant CSRF failure.
        using var signOut = new HttpRequestMessage(HttpMethod.Post, "/internal/operator/session/sign-out");
        signOut.Headers.Add(
            "Cookie",
            signed.CookieHeader + "; " + SessionCookieNames.Session + "="
                + WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32)));
        signOut.Headers.Add("Origin", OperatorHttpTestHost.Origin);
        signOut.Headers.Add("X-XSRF-TOKEN", signed.XsrfToken);
        using var signOutResponse = await client.SendAsync(signOut, Token);
        signOutResponse.StatusCode.ShouldBe(HttpStatusCode.NoContent);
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

        using var foreignOrigin = await SendAsync(
            firstClient, HttpMethod.Post, "/internal/operator/session/sign-out", first, proof: true,
            origin: "https://another-host.evidgate.test");
        foreignOrigin.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(foreignOrigin)).ShouldBe("csrf_failed");
        (await host.LiveSessionCountAsync(subject)).ShouldBe(2L);

        using var missingOrigin = await SendAsync(
            firstClient, HttpMethod.Post, "/internal/operator/session/sign-out", first, proof: true, origin: null);
        missingOrigin.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(missingOrigin)).ShouldBe("csrf_failed");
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
    public void Every_operator_route_has_a_class_and_the_discovered_set_is_the_expected_one()
    {
        using var host = new OperatorHttpTestHost(fixture);

        OperatorHttpRoutes.Descriptions(host).ShouldBe(OperatorHttpRoutes.Expected());
    }

    [Fact]
    public async Task Every_non_session_class_is_refused_without_changes_or_a_tenant_transaction()
    {
        var subject = NewSubject();
        using var host = new OperatorHttpTestHost(fixture);
        await host.SeedOperatorAsync(subject);
        using var client = host.CreateOperatorClient();
        var signed = await host.SignInAsync(client, subject);
        var auditBefore = await host.AuditCountAsync(subject);
        var sessionBefore = await host.SessionCountAsync(subject);
        var scopesBefore = host.TenantScopes.Opens;
        var expected = OperatorHttpRoutes.Expected().ToDictionary(route => (route.Method, route.Template));
        var refused = 0;
        var staffCommands = new List<string>();
        var grantRoutes = new List<string>();

        foreach (var endpoint in OperatorHttpRoutes.Discover(host))
        {
            var method = OperatorHttpRoutes.MethodOf(endpoint);
            var template = OperatorHttpRoutes.TemplateOf(endpoint);
            var path = OperatorHttpRoutes.PathOf(endpoint);
            expected.ShouldContainKey((method, template), $"unexpected operator route {method} {template}");

            var metadata = endpoint.Metadata.GetMetadata<OperatorAccessMetadata>();
            metadata.ShouldNotBeNull($"operator route {template} declares no access class");
            metadata.Access.ShouldBe(expected[(method, template)].Access, template);
            metadata.AnonymousEntry.ShouldBe(expected[(method, template)].AnonymousEntry, template);

            if (metadata.Access == OperatorAccess.Session)
            {
                continue;
            }

            // A named staff command is opened for a signed-in operator on purpose; the set is pinned below.
            if (metadata.StaffCommand)
            {
                staffCommands.Add($"{method} {template}");
                continue;
            }

            // A billing route naming its organization reaches its handler, where the database function it calls
            // checks the grant; the set is pinned below and its refusals have their own tests.
            if (metadata is { Access: OperatorAccess.Billing, Permission: not null }
                && template.Contains("{o:guid}", StringComparison.Ordinal))
            {
                grantRoutes.Add($"{method} {template}");
                continue;
            }

            using var request = new HttpRequestMessage(new HttpMethod(method), path);
            AddProof(request, signed, proof: true);
            using var response = await client.SendAsync(request, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {template} ({metadata.Access})");
            (await ErrorCodeAsync(response)).ShouldBe("forbidden");
            refused++;

            var expectedAudit = await host.AuditCountAsync(subject);
            expectedAudit.ShouldBe(auditBefore, $"{method} {template} changed the audit count");
        }

        refused.ShouldBeGreaterThan(0, "the operator ingress must declare at least one non-session class");
        var expectedStaffCommands = new[]
        {
            "POST /internal/operator/healing/switch",
            "POST /internal/operator/hosted-execution/switch",
            "POST /internal/operator/hosted-workers",
            "POST /internal/operator/hosted-workers/{id:guid}/revoke",
            "POST /internal/operator/mail/diagnostics",
            "POST /internal/operator/orgs/{o:guid}/runs/{r:guid}/evaluations",
            "POST /internal/operator/orgs/{o:guid}/service-identities/revoke-all",
            "POST /internal/operator/sign-up/switch",
            "PUT /internal/operator/ai-spend/global-cap",
            "PUT /internal/operator/plans/{code}",
        };
        staffCommands.Order(StringComparer.Ordinal).ToArray().ShouldBe(
            expectedStaffCommands,
            customMessage: "a new staff command must be added here on purpose");
        grantRoutes.Order(StringComparer.Ordinal).ToArray().ShouldBe(
            [
                "GET /internal/operator/orgs/{o:guid}/plan-assignment",
                "PUT /internal/operator/orgs/{o:guid}/plan-assignment",
            ],
            customMessage: "a new grant-checked billing route must be added here on purpose");
        host.TenantScopes.Opens.ShouldBe(scopesBefore, "a refused request must open no tenant transaction");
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
            responses.Count(response => response.StatusCode == HttpStatusCode.Unauthorized).ShouldBe(1);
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

    private static Task<HttpResponseMessage> SendSessionAsync(HttpClient client, SignedInOperator signed) =>
        SendAsync(client, HttpMethod.Get, "/internal/operator/session", signed, proof: false);

    private static Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        SignedInOperator signed,
        bool proof,
        string? origin = OperatorHttpTestHost.Origin)
    {
        var request = new HttpRequestMessage(method, path);
        AddProof(request, signed, proof, origin);
        return client.SendAsync(request, Token);
    }

    private static void AddProof(
        HttpRequestMessage request,
        SignedInOperator signed,
        bool proof,
        string? origin = OperatorHttpTestHost.Origin)
    {
        if (proof)
        {
            request.Headers.Add("Cookie", signed.CookieHeader);
            if (origin is not null)
            {
                request.Headers.Add("Origin", origin);
            }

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
