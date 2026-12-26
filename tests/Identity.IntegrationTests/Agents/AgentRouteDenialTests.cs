using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Agents;

/// <summary>
/// Only the job claim, the heartbeat and the four evidence writes of a leased job are open to an agent: a real agent
/// token is refused on every other tenant route
/// with the agent denial, the anonymous-by-design routes are named here (an agent token is simply ignored there), a
/// route reachable without being named fails the case, and the named tenant routes neither allow nor write anything.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AgentRouteDenialTests(DatabaseFixture fixture) : CatalogueTestBase(fixture)
{
    private static readonly CiKeyMaterial Keys = CiKeyMaterial.Create();

    /// <summary>The routes a caller with no credential may reach by design; an agent token changes nothing there.</summary>
    internal static readonly Dictionary<(string Method, string Template), string> AnonymousByDesign = new()
    {
        [("DELETE", "/v1/auth/link/pending")] = "pre-tenant link completion (no tenant, no caller)",
        [("DELETE", "/v1/auth/sessions/{s}")] = "pre-tenant session ending (no tenant, no caller)",
        [("GET", "/v1/auth/link/pending")] = "pre-tenant link completion (no tenant, no caller)",
        [("GET", "/v1/auth/oidc/{provider}/callback")] = "pre-tenant federated login callback",
        [("GET", "/v1/auth/oidc/{provider}/start")] = "pre-tenant federated login start",
        [("GET", "/v1/auth/providers")] = "pre-tenant provider list",
        [("GET", "/v1/auth/sessions")] = "pre-tenant session read",
        [("GET", "/v1/shared-report")] = "anonymous report share: the share token is the credential",
        [("POST", "/v1/agents/token")] = "the pre-tenant agent exchange itself",
        [("POST", "/v1/hosted-workers/token")] = "the hosted worker exchange: it takes no bearer credential",
        [("POST", "/v1/auth/invite-token")] = "pre-tenant invite token",
        [("POST", "/v1/auth/sign-up")] = "pre-tenant sign-up start",
        [("POST", "/v1/auth/link/confirm")] = "pre-tenant link confirm",
        [("POST", "/v1/auth/link/{provider}")] = "pre-tenant link start",
        [("POST", "/v1/auth/logout")] = "pre-tenant logout",
        [("POST", "/v1/auth/magic-link/request")] = "pre-tenant magic link request",
        [("POST", "/v1/auth/magic-link/verify")] = "pre-tenant magic link verify",
        [("POST", "/v1/auth/sessions/revoke-all")] = "pre-tenant own sessions revoke",
        [("POST", "/v1/auth/users/{u}/sessions/revoke-all")] = "pre-tenant member sessions revoke",
        [("POST", "/v1/ci/token")] = "pre-tenant CI credential exchange",
        [("POST", "/v1/dev/session")] = "development-only sign-in (not served in Production)",
        [("POST", "/v1/webhooks/email-provider")] = "anonymous provider callback, signed",
    };

    private static readonly HashSet<(string Method, string Template)> OpenToAgents =
    [
        ("POST", "/v1/agents/jobs/claim"),
        ("POST", "/v1/jobs/{j}/heartbeat"),
        ("POST", "/v1/runs/{r}/events"),
        ("POST", "/v1/runs/{r}/finalize"),
        ("POST", "/v1/artifacts/upload-url"),
        ("POST", "/v1/artifacts/{a}/complete"),
    ];

    [Fact]
    public async Task AgentToken_IsRefusedOnEveryOtherTenantRoute_AndSucceedsOnlyOnNamedRoutes()
    {
        var world = await MintAsync();
        await using var host = AgentTestHarness.Host(Fixture, Keys, world.Org, world.Project, world.Admin, world.Clock);
        using var client = host.CreateClient();
        // The token was minted on an earlier host of the same database and keys; mint on this host's clock instead.
        var minted = await AgentTestHarness.TokenAsync(
            client,
            AgentTestHarness.SignAssertion(world.Key, world.Created.Id, world.Clock.GetUtcNow()),
            Token);

        var served = ServedRouteTable.From(host.Services);
        var reached = new List<string>();
        var violations = new List<string>();
        var open = 0;

        foreach (var route in served)
        {
            var path = PathOf(route.Template, world.Org, world.Project);
            var body = route.Method is "POST" or "PUT" or "PATCH" ? new JsonObject() : null;
            using var response = await AgentTestHarness.SendAsync(client, new HttpMethod(route.Method), path, body, minted.Token, cancellationToken: Token);
            var status = (int)response.StatusCode;
            var text = await response.Content.ReadAsStringAsync(Token);
            var named = AnonymousByDesign.ContainsKey((route.Method, route.Template));

            if (OpenToAgents.Contains((route.Method, route.Template)))
            {
                open++;
                if (response.StatusCode == HttpStatusCode.Forbidden)
                {
                    violations.Add($"{route}: is open to an agent but answered 403: {Shorten(text)}");
                }
            }
            else if (!named)
            {
                var isAgentRefusal = response.StatusCode == HttpStatusCode.Forbidden
                    && text.Contains("\"permission_denied\"", StringComparison.Ordinal)
                    && text.Contains("this route is not open to an agent", StringComparison.Ordinal);
                if (!isAgentRefusal)
                {
                    violations.Add($"{route}: answered {status} to an agent token, expected the 403 agent denial: {Shorten(text)}");
                }
            }
            else if (status is >= 200 and < 300)
            {
                reached.Add(route.ToString());
            }
            else if (text.Contains("this route is not open to an agent", StringComparison.Ordinal))
            {
                violations.Add($"{route}: is named anonymous by design but answered the agent denial");
            }
        }

        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
        open.ShouldBe(OpenToAgents.Count, "every route opened to agents is served");
        reached.ShouldNotBeEmpty("at least GET /v1/auth/providers answers 2xx to an agent token as to any caller");

        // A route that became agent-reachable must be named, or this fails: the observed set is the route table itself.
        var servedNamed = served.Where(route => AnonymousByDesign.ContainsKey((route.Method, route.Template))).Select(route => route.ToString()).ToHashSet(StringComparer.Ordinal);
        reached.Where(name => !servedNamed.Contains(name)).ShouldBeEmpty("a reached route must be named anonymous by design");
    }

    [Fact]
    public async Task NamedTenantRoutes_RefuseAnAgentToken_AndWriteNothing()
    {
        var world = await MintAsync();
        await using var host = AgentTestHarness.Host(Fixture, Keys, world.Org, world.Project, world.Admin, world.Clock);
        using var client = host.CreateClient();
        var minted = await AgentTestHarness.TokenAsync(
            client,
            AgentTestHarness.SignAssertion(world.Key, world.Created.Id, world.Clock.GetUtcNow()),
            Token);

        var served = ServedRouteTable.From(host.Services);
        var named = new (string Name, ServedRoute Route)[]
        {
            ("run create", Single(served, route => route.Method == "POST" && route.Template == "/v1/projects/{p}/runs")),
            ("run cancel", Single(served, route => route.Method == "POST" && route.Template == "/v1/runs/{r}/cancel")),
            ("report reprocess", Single(served, route => route.Method == "POST" && route.Template == "/v1/runs/{r}/reprocess")),
            ("run decision", Single(served, route => route.Method == "GET" && route.Template == "/v1/runs/{r}/decision")),
            ("policy write", Single(served, route => route.Method == "POST" && route.Template == "/v1/projects/{p}/policies")),
            ("healing approve", Single(served, route =>
                route.Method == "POST" && route.Template == "/v1/orgs/{o}/healing/optin-requests/{id}/approve")),
            ("project write", Single(served, route => route.Method == "PATCH" && route.Template == "/v1/projects/{p}")),
        };

        var rowsBefore = await OrgRowCounter.CountAsync(Fixture, world.Org, Token);
        foreach (var (name, route) in named)
        {
            var request = RouteRequests.Build(route, RouteRequestContext.Fresh(world.Org, world.Project));
            using var message = new HttpRequestMessage(request.Method, request.Url);
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", minted.Token);
            if (request.Body is not null)
            {
                message.Content = new StringContent(request.Body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
            }

            if (request.IfMatch is not null)
            {
                message.Headers.TryAddWithoutValidation("If-Match", request.IfMatch);
            }

            if (request.IdempotencyKey is not null)
            {
                message.Headers.TryAddWithoutValidation("Idempotency-Key", request.IdempotencyKey);
            }

            using var response = await client.SendAsync(message, Token);
            var text = await response.Content.ReadAsStringAsync(Token);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{name} ({route}) must refuse an agent token: {text}");
            text.ShouldContain("this route is not open to an agent", Case.Sensitive, name);
        }

        var rowsAfter = await OrgRowCounter.CountAsync(Fixture, world.Org, Token);
        rowsAfter.ShouldBe(rowsBefore, "a refused agent request writes no row");
    }

    private async Task<World> MintAsync()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, _) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();
        var created = await AgentTestHarness.CreateIdentityAsync(client, org, pool, cancellationToken: Token);
        var key = AgentTestHarness.ImportKey(created.Bundle);
        _ = await AgentTestHarness.TokenAsync(client, AgentTestHarness.SignAssertion(key, created.Id, clock.GetUtcNow()), Token);

        return new World(org, project, admin, clock, created, key);
    }

    private static ServedRoute Single(IReadOnlyList<ServedRoute> served, Func<ServedRoute, bool> match)
    {
        var matches = served.Where(match).ToList();
        matches.Count.ShouldBe(1, "expected exactly one served route for the named probe");
        return matches[0];
    }

    internal static string PathOf(string template, Guid org, Guid project) =>
        Regex.Replace(template, @"\{[^}]+\}", match => match.Value switch
        {
            "{o}" => org.ToString("D"),
            "{p}" => project.ToString("D"),
            // An integer segment: a guid would not match the route, and a 404 proves nothing about the agent.
            "{version_no}" => "1",
            _ => Guid.CreateVersion7().ToString("D"),
        });

    private static string Shorten(string text) => text.Length <= 200 ? text : text[..200];

    private sealed record World(
        Guid Org,
        Guid Project,
        Guid Admin,
        Microsoft.Extensions.Time.Testing.FakeTimeProvider Clock,
        Evidgate.Modules.Identity.Contracts.ServiceIdentityCreatedResponse Created,
        System.Security.Cryptography.ECDsa Key);
}
