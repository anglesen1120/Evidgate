using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Testing;
using Identity.IntegrationTests.Agents;
using Identity.IntegrationTests.Operators.Http;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Hosted;

/// <summary>
/// Who may claim a hosted job: a live hosted worker and nobody else, and that worker's token opens nothing but the
/// claim. Admission is on, so the worker's own call goes all the way to the queue.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedClaimCallerTests(DatabaseFixture fixture)
{
    private const string NotAWorker = "only a hosted worker may use this route";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_member_of_every_role_is_refused_the_claim()
    {
        await using var world = await HostedWorld.CreateAsync(fixture, hostedAdmission: true);
        await ShouldClaimAsync(world);
        var roles = (await world.ScalarAsync<string>(
            "select string_agg(code, ',' order by code) from public.role where org_id is null and kind = 'member'"))
            .Split(',');
        roles.Length.ShouldBeGreaterThanOrEqualTo(5);
        roles.ShouldContain("tenant_admin");

        foreach (var role in roles)
        {
            var member = await world.Host.SignInMemberAsync(world.TenantClient, world.Org, world.Project, role);
            using var request = OperatorHttpTenantCredentials.Request(
                HttpMethod.Post, HostedWorld.ClaimRoute, member, mutation: true);
            using var response = await world.TenantClient.SendAsync(request, Token);

            var refusal = await AgentTestHarness.RefusalAsync(response, Token);
            refusal.Status.ShouldBe(HttpStatusCode.Forbidden, $"{role}: {refusal.Body}");
            refusal.Body.ShouldContain(NotAWorker, customMessage: role);
        }
    }

    [Fact]
    public async Task Every_other_credential_and_no_credential_are_refused_the_claim()
    {
        await using var world = await HostedWorld.CreateAsync(fixture, hostedAdmission: true);
        await ShouldClaimAsync(world);
        var admin = await world.Host.SignInMemberAsync(world.TenantClient, world.Org, world.Project, "tenant_admin");
        var minted = await OperatorHttpTenantCredentials.MintAsync(
            world.TenantClient, admin, world.Host.Clock.GetUtcNow().AddDays(1));
        var (_, agentKey, agentToken) = await world.CreateAgentAsync(admin);
        using var _ = agentKey;

        foreach (var (name, bearer, status, reason) in new[]
                 {
                     ("CI token", minted.CiToken, HttpStatusCode.Forbidden, NotAWorker),
                     ("project API token", minted.ApiToken, HttpStatusCode.Forbidden, "permission_denied"),
                     ("tenant agent", agentToken, HttpStatusCode.Forbidden, "permission_denied"),
                     ("no credential", null, HttpStatusCode.Unauthorized, "unauthenticated"),
                 })
        {
            using var response = await world.ClaimAsync(bearer);
            var refusal = await AgentTestHarness.RefusalAsync(response, Token);
            refusal.Status.ShouldBe(status, $"{name}: {refusal.Body}");
            refusal.Body.ShouldContain(reason, customMessage: name);
        }

        // A staff session is no credential at all on the tenant surface, and its own ingress has no such route.
        using var staff = StaffClaim(world.Signed);
        using var onTenant = await world.TenantClient.SendAsync(staff, Token);
        onTenant.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, "operator session on the tenant listener");
        using var again = StaffClaim(world.Signed);
        using var onOperator = await world.OperatorClient.SendAsync(again, Token);
        ((int)onOperator.StatusCode).ShouldBeInRange(400, 499, "operator session on the operator listener");
    }

    [Fact]
    public async Task A_revoked_or_expired_worker_is_refused_on_the_claim_and_on_the_exchange()
    {
        await using var world = await HostedWorld.CreateAsync(fixture, hostedAdmission: true);
        using var revoked = await world.CreateWorkerAsync("revoked");
        using var expired = await world.CreateWorkerAsync("expired");
        var revokedToken = await world.WorkerTokenAsync(revoked);
        var expiredToken = await world.WorkerTokenAsync(expired);
        foreach (var token in new[] { revokedToken, expiredToken })
        {
            using var live = await world.ClaimAsync(token);
            live.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using (var revocation = await world.RevokeAsync(revoked.Id))
        {
            revocation.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await world.ExpireAsync(expired.Id);

        foreach (var (worker, token, name) in new[] { (revoked, revokedToken, "revoked"), (expired, expiredToken, "expired") })
        {
            using var claim = await world.ClaimAsync(token);
            claim.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"{name}: the token issued before");
            using var exchange = await world.ExchangeAsync(world.Assertion(worker.Key, worker.Id));
            exchange.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"{name}: a fresh assertion");
        }
    }

    [Fact]
    public async Task A_replayed_assertion_buys_nothing_and_an_assertion_is_no_claim_credential()
    {
        await using var world = await HostedWorld.CreateAsync(fixture, hostedAdmission: true);
        using var worker = await world.CreateWorkerAsync();
        var assertion = world.Assertion(worker.Key, worker.Id);
        using (var first = await world.ExchangeAsync(assertion))
        {
            first.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using var replay = await world.ExchangeAsync(assertion);
        replay.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        foreach (var (name, bearer) in new[]
                 {
                     ("spent assertion", assertion),
                     ("unspent assertion", world.Assertion(worker.Key, worker.Id)),
                 })
        {
            using var claim = await world.ClaimAsync(bearer);
            claim.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, name);
        }
    }

    [Fact]
    public async Task The_worker_token_is_refused_on_every_other_served_route()
    {
        await using var world = await HostedWorld.CreateAsync(fixture, hostedAdmission: true);
        using var worker = await world.CreateWorkerAsync();
        var token = await world.WorkerTokenAsync(worker);
        using (var control = await world.ClaimAsync(token))
        {
            control.StatusCode.ShouldBe(HttpStatusCode.OK, "positive control: the token is live");
        }

        var served = ServedRouteTable.From(world.Host.Services);
        served.Count.ShouldBeGreaterThan(150);
        var claim = served.Where(route => route.Method == "POST" && route.Template == HostedWorld.ClaimRoute).ToList();
        claim.Count.ShouldBe(1);
        var violations = new List<string>();

        foreach (var route in served.Except(claim))
        {
            var path = AgentRouteDenialTests.PathOf(route.Template, world.Org, world.Project);
            var (status, text) = await SendAsync(world, route, path, token);

            if (AgentRouteDenialTests.AnonymousByDesign.ContainsKey((route.Method, route.Template)))
            {
                // The route reads no bearer, so the token may open nothing there that no credential opens.
                if ((int)status < 300 && (int)(await SendAsync(world, route, path, bearer: null)).Status >= 300)
                {
                    violations.Add($"{route}: answered {(int)status} to a worker token and refused no credential");
                }
            }
            else if (status != HttpStatusCode.Forbidden
                || !text.Contains("this route is not open to a hosted worker", StringComparison.Ordinal))
            {
                violations.Add($"{route}: answered {(int)status}, expected the hosted worker denial: {Shorten(text)}");
            }
        }

        var operatorRoutes = OperatorHttpRoutes.Discover(world.Host)
            .Where(endpoint => !OperatorHttpRoutes.IsAnonymous(endpoint))
            .ToList();
        operatorRoutes.ShouldNotBeEmpty();
        foreach (var endpoint in operatorRoutes)
        {
            var method = OperatorHttpRoutes.MethodOf(endpoint);
            using var response = await AgentTestHarness.SendAsync(
                world.OperatorClient, new HttpMethod(method), OperatorHttpRoutes.PathOf(endpoint), bearer: token,
                cancellationToken: Token);
            if (response.StatusCode != HttpStatusCode.Unauthorized)
            {
                violations.Add($"{method} {OperatorHttpRoutes.TemplateOf(endpoint)}: answered {(int)response.StatusCode}");
            }
        }

        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }

    private static async Task<(HttpStatusCode Status, string Text)> SendAsync(
        HostedWorld world, ServedRoute route, string path, string? bearer)
    {
        using var response = await AgentTestHarness.SendAsync(
            world.TenantClient,
            new HttpMethod(route.Method),
            path,
            route.Method is "POST" or "PUT" or "PATCH" ? new JsonObject() : null,
            bearer: bearer,
            cancellationToken: Token);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Token));
    }

    private static HttpRequestMessage StaffClaim(SignedInOperator signed)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, HostedWorld.ClaimRoute);
        request.Headers.Add("Cookie", signed.CookieHeader);
        request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
        request.Headers.Add("X-XSRF-TOKEN", signed.XsrfToken);
        request.Headers.Add("Idempotency-Key", Guid.CreateVersion7().ToString("N"));
        return request;
    }

    /// <summary>The positive control of every refusal: the same request with a worker token is answered.</summary>
    private static async Task ShouldClaimAsync(HostedWorld world)
    {
        using var worker = await world.CreateWorkerAsync();
        using var response = await world.ClaimAsync(await world.WorkerTokenAsync(worker));
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        using var body = JsonDocument.Parse(text);
        (body.RootElement.TryGetProperty("job", out var job) && job.ValueKind != JsonValueKind.Null).ShouldBeFalse();
    }

    private static string Shorten(string text) => text.Length <= 200 ? text : text[..200];
}
