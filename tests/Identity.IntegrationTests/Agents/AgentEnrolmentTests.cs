using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Agents;

/// <summary>
/// The enrolment half of the agent identity: the create route answers the private key once and never again
/// (list, audit rows, idempotency store or logs), and the bundle it writes signs an assertion the server accepts
/// for a 15-minute token on the fixed clock.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AgentEnrolmentTests(DatabaseFixture fixture) : CatalogueTestBase(fixture)
{
    private static readonly CiKeyMaterial Keys = CiKeyMaterial.Create();

    [Fact]
    public async Task Create_ReturnsTheBundleOnce_AndNoOtherSurfaceHoldsTheKey()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, _) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        var logs = new CapturingLoggerProvider();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock, logs);
        using var client = host.CreateClient();

        var idempotencyBefore = await AgentTestHarness.ScalarAsync<long>(
            Fixture, "select count(*) from public.idempotency_record where org_id = @org", Token, ("org", org));

        using var response = await AgentTestHarness.SendAsync(
            client, HttpMethod.Post, $"/v1/orgs/{org:D}/service-identities",
            new JsonObject { ["name"] = "worker one", ["pool_id"] = pool.ToString("D") },
            cancellationToken: Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        response.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue("the answer holds a private key and is never cached");

        var created = JsonSerializer.Deserialize<ServiceIdentityCreatedResponse>(body, AgentTestHarness.Json)!;
        created.Name.ShouldBe("worker one");
        created.PoolId.ShouldBe(pool);
        created.ExpiresAt.ShouldBe(AgentTestHarness.FixedNow.AddDays(90));
        created.Bundle.Version.ShouldBe(1);
        created.Bundle.IdentityId.ShouldBe(created.Id);
        created.Bundle.PoolId.ShouldBe(pool);
        created.Bundle.PrivateKey.ShouldContain("PRIVATE", Case.Sensitive);
        body.ShouldContain(AgentTestHarness.KeySlice(created.Bundle.PrivateKey));

        using var key = AgentTestHarness.ImportKey(created.Bundle);
        var fingerprint = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(key.ExportSubjectPublicKeyInfo()));
        created.Bundle.PublicKeyFingerprint.ShouldBe(fingerprint, "the fingerprint is over the public half of the written key");

        // The list never carries key material.
        using var list = await AgentTestHarness.SendAsync(
            client, HttpMethod.Get, $"/v1/orgs/{org:D}/service-identities?limit=50", cancellationToken: Token);
        var listBody = await list.Content.ReadAsStringAsync(Token);
        list.StatusCode.ShouldBe(HttpStatusCode.OK, listBody);
        var listed = JsonSerializer.Deserialize<ServiceIdentityListResponse>(listBody, AgentTestHarness.Json)!;
        listed.Items.Select(item => item.Id).ShouldContain(created.Id);
        listBody.ShouldNotContain("PRIVATE KEY", Case.Sensitive);
        listBody.ShouldNotContain(AgentTestHarness.KeySlice(created.Bundle.PrivateKey));

        // A second create is a second identity with its own key: no reply is remembered, and no idempotency row exists.
        var second = await AgentTestHarness.CreateIdentityAsync(client, org, pool, "worker two", cancellationToken: Token);
        second.Id.ShouldNotBe(created.Id);
        second.Bundle.PrivateKey.ShouldNotBe(created.Bundle.PrivateKey);
        var idempotencyAfter = await AgentTestHarness.ScalarAsync<long>(
            Fixture, "select count(*) from public.idempotency_record where org_id = @org", Token, ("org", org));
        idempotencyAfter.ShouldBe(idempotencyBefore, "create writes no idempotency record");

        // The audit trail names the action and object, never the key.
        var createdAudit = await AgentTestHarness.ScalarAsync<long>(
            Fixture,
            "select count(*) from public.audit_log where org_id = @org and action = 'service_identity.create'",
            Token, ("org", org));
        createdAudit.ShouldBe(2, "one audit row per created identity");
        var leakedAudit = await AgentTestHarness.ScalarAsync<long>(
            Fixture,
            "select count(*) from public.audit_log where org_id = @org and metadata::text like '%' || @slice || '%'",
            Token, ("org", org), ("slice", AgentTestHarness.KeySlice(created.Bundle.PrivateKey)));
        leakedAudit.ShouldBe(0);

        // No captured log line, rendered or structured, holds the key body.
        logs.Entries.SelectMany(entry => entry.Texts)
            .Any(text => text.Contains(AgentTestHarness.KeySlice(created.Bundle.PrivateKey), StringComparison.Ordinal)
                || text.Contains("BEGIN " + "PRIVATE KEY", StringComparison.Ordinal))
            .ShouldBeFalse("no log line may carry the private key");
    }

    [Fact]
    public async Task ServerWrittenBundle_SignsAnAssertion_ForAFifteenMinuteToken()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, _) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        var created = await AgentTestHarness.CreateIdentityAsync(client, org, pool, cancellationToken: Token);
        using var key = AgentTestHarness.ImportKey(created.Bundle);
        var assertion = AgentTestHarness.SignAssertion(key, created.Id, clock.GetUtcNow());

        var token = await AgentTestHarness.TokenAsync(client, assertion, Token);
        token.PoolId.ShouldBe(pool);
        token.ExpiresAt.ShouldBe(AgentTestHarness.FixedNow.AddMinutes(15), "the token lives exactly fifteen minutes of the server clock");

        var payload = Payload(token.Token);
        payload.GetProperty("token_use").GetString().ShouldBe("agent");
        payload.GetProperty("sub").GetString().ShouldBe("agent:" + created.Id.ToString("D"));
        payload.GetProperty("org_id").GetString().ShouldBe(org.ToString("D"));
        payload.GetProperty("pool_id").GetString().ShouldBe(pool.ToString("D"));
        payload.GetProperty("service_identity_id").GetString().ShouldBe(created.Id.ToString("D"));
        var permissions = payload.GetProperty("perm").EnumerateArray().Select(value => value.GetString()).ToArray();
        permissions.ShouldContain("job:claim");
        permissions.ShouldContain("job:execute");
        permissions.ShouldNotContain("artifact:write");
        permissions.ShouldNotContain("event:write");

        // The token authenticates as an agent: a tenant route answers the agent refusal, not "no caller".
        using var tenant = await AgentTestHarness.SendAsync(
            client, HttpMethod.Get, $"/v1/orgs/{org:D}/service-identities?limit=1", bearer: token.Token, cancellationToken: Token);
        var refusal = await AgentTestHarness.RefusalAsync(tenant, Token);
        refusal.Status.ShouldBe(HttpStatusCode.Forbidden);
        refusal.Code.ShouldBe("permission_denied");

        // The exchange touched last_seen_at through the list view.
        using var list = await AgentTestHarness.SendAsync(
            client, HttpMethod.Get, $"/v1/orgs/{org:D}/service-identities?limit=50", cancellationToken: Token);
        var listed = JsonSerializer.Deserialize<ServiceIdentityListResponse>(
            await list.Content.ReadAsStringAsync(Token), AgentTestHarness.Json)!;
        listed.Items.Single(item => item.Id == created.Id).LastSeenAt.ShouldBe(AgentTestHarness.FixedNow);
    }

    private static JsonElement Payload(string jwt)
    {
        var segment = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
        segment = segment.PadRight(segment.Length + ((4 - (segment.Length % 4)) % 4), '=');
        using var document = JsonDocument.Parse(Convert.FromBase64String(segment));
        return document.RootElement.Clone();
    }
}
