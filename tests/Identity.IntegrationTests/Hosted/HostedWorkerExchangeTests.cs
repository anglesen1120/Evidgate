using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Testing;
using Identity.IntegrationTests.Agents;
using Identity.IntegrationTests.Operators.Http;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Hosted;

/// <summary>
/// <c>POST /v1/hosted-workers/token</c>: a live worker's assertion buys one short token, every refusal is one body,
/// and an agent's credential and a worker's never open each other's exchange.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedWorkerExchangeTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_signed_assertion_buys_one_token_of_at_most_fifteen_minutes()
    {
        await using var world = await HostedWorld.CreateAsync(fixture);
        using var worker = await world.CreateWorkerAsync();
        var assertion = world.Assertion(worker.Key, worker.Id);

        using var response = await world.ExchangeAsync(assertion);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        OperatorHttpTestHost.ShouldBeNoStore(response);
        var body = System.Text.Json.JsonSerializer.Deserialize<HostedWorkerTokenResponse>(
            await response.Content.ReadAsStringAsync(Token), AgentTestHarness.Json)!;
        var claims = AgentTestHarness.Payload(body.Token);
        claims.GetProperty("token_use").GetString().ShouldBe("hosted_worker");
        claims.GetProperty("sub").GetString().ShouldBe(worker.Id.ToString("D"));
        (claims.GetProperty("exp").GetInt64() - world.Host.Clock.GetUtcNow().ToUnixTimeSeconds())
            .ShouldBeInRange(1, 900);

        using var replay = await world.ExchangeAsync(assertion);
        replay.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("wrong-audience")]
    [InlineData("other-key")]
    [InlineData("unknown-worker")]
    [InlineData("revoked")]
    [InlineData("expired")]
    [InlineData("replayed")]
    public async Task Every_refusal_is_the_same_answer(string kind)
    {
        await using var world = await HostedWorld.CreateAsync(fixture);
        using var worker = await world.CreateWorkerAsync();
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var canonical = await world.ExchangeAsync("not-a-jwt");
        var expected = await AgentTestHarness.RefusalAsync(canonical, Token);
        expected.Status.ShouldBe(HttpStatusCode.Unauthorized);
        expected.Code.ShouldBe("unauthenticated");

        string assertion;
        switch (kind)
        {
            case "wrong-audience":
                assertion = world.Assertion(worker.Key, worker.Id, AgentTestHarness.AgentAudience);
                break;
            case "other-key":
                assertion = world.Assertion(other, worker.Id);
                break;
            case "unknown-worker":
                assertion = world.Assertion(worker.Key, Guid.CreateVersion7());
                break;
            case "revoked":
                using (var revoked = await world.RevokeAsync(worker.Id))
                {
                    revoked.StatusCode.ShouldBe(HttpStatusCode.OK);
                }

                assertion = world.Assertion(worker.Key, worker.Id);
                break;
            case "expired":
                await ExpireAsync(world, worker.Id);
                assertion = world.Assertion(worker.Key, worker.Id);
                break;
            default:
                assertion = world.Assertion(worker.Key, worker.Id);
                using (var first = await world.ExchangeAsync(assertion))
                {
                    first.StatusCode.ShouldBe(HttpStatusCode.OK);
                }

                break;
        }

        using var response = await world.ExchangeAsync(assertion);
        var actual = await AgentTestHarness.RefusalAsync(response, Token);

        actual.Status.ShouldBe(HttpStatusCode.Unauthorized, kind);
        actual.Body.ShouldBe(expected.Body, kind);
    }

    [Fact]
    public async Task An_agent_assertion_and_a_worker_assertion_each_open_only_their_own_exchange()
    {
        await using var world = await HostedWorld.CreateAsync(fixture);
        using var worker = await world.CreateWorkerAsync();
        var pool = await AgentTestHarness.SeedPoolAsync(fixture, world.Org, Token);
        var admin = await world.Host.SignInMemberAsync(world.TenantClient, world.Org, world.Project, "tenant_admin");
        var body = new JsonObject
        {
            ["name"] = "agent",
            ["pool_id"] = pool.ToString("D"),
            ["expires_at"] = world.Host.Clock.GetUtcNow().AddDays(1).ToString("O", CultureInfo.InvariantCulture),
        }.ToJsonString();
        using var request = OperatorHttpTenantCredentials.Request(
            HttpMethod.Post, $"/v1/orgs/{world.Org:D}/service-identities", admin, body, mutation: true);
        using var createdResponse = await world.TenantClient.SendAsync(request, Token);
        var text = await createdResponse.Content.ReadAsStringAsync(Token);
        createdResponse.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        var identity = System.Text.Json.JsonSerializer.Deserialize<ServiceIdentityCreatedResponse>(
            text, AgentTestHarness.Json)!;
        using var agentKey = AgentTestHarness.ImportKey(identity.Bundle);
        var agent = await AgentTestHarness.TokenAsync(
            world.TenantClient,
            AgentTestHarness.SignAssertion(agentKey, identity.Id, world.Host.Clock.GetUtcNow()),
            Token);
        using var claim = await AgentTestHarness.SendAsync(
            world.TenantClient, HttpMethod.Post, "/v1/hosted-workers/jobs/claim", bearer: agent.Token,
            cancellationToken: Token);
        claim.StatusCode.ShouldBe(HttpStatusCode.Forbidden, "an agent token does not open the hosted claim");

        foreach (var audience in new[] { AgentTestHarness.AgentAudience, HostedWorld.Audience })
        {
            using var agentAtHosted = await world.ExchangeAsync(world.Assertion(agentKey, identity.Id, audience));
            agentAtHosted.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, audience);

            using var workerAtAgent = await AgentTestHarness.ExchangeAsync(
                world.TenantClient, world.Assertion(worker.Key, worker.Id, audience), cancellationToken: Token);
            workerAtAgent.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, audience);
        }
    }

    [Fact]
    public async Task Without_a_signing_key_the_exchange_is_unavailable()
    {
        using var host = new OperatorHttpTestHost(fixture);
        using var client = host.CreateTenantClient();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        using var response = await AgentTestHarness.SendAsync(
            client,
            HttpMethod.Post,
            "/v1/hosted-workers/token",
            new JsonObject { ["assertion"] = AgentTestHarness.SignAssertion(key, Guid.CreateVersion7(), host.Clock.GetUtcNow()) },
            cancellationToken: Token);

        var refusal = await AgentTestHarness.RefusalAsync(response, Token);
        refusal.Status.ShouldBe(HttpStatusCode.ServiceUnavailable, refusal.Body);
        refusal.Code.ShouldBe("unavailable");
    }

    // The row guard keeps a worker's lifetime fixed, so the superuser lifts it for the one update.
    private static Task ExpireAsync(HostedWorld world, Guid workerId) =>
        world.Host.ExecuteSuperuserSqlAsync(
            """
            set session_replication_role = replica;
            update public.hosted_worker
               set created_at = now() - interval '2 hours', expires_at = now() - interval '1 hour'
             where id = @id;
            set session_replication_role = origin;
            """,
            ("id", workerId));
}
