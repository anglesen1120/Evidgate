using System.Net;
using System.Text.Json;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Agents;

/// <summary>
/// Revocation and expiry bind the next request, not only the next exchange: the unexpired token minted before is
/// refused with the typed code, a wrong-key caller still gets the generic 401, and the delete route writes one
/// audit row however often it is called.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AgentRevocationTests(DatabaseFixture fixture) : CatalogueTestBase(fixture)
{
    private static readonly CiKeyMaterial Keys = CiKeyMaterial.Create();

    [Fact]
    public async Task RevokedIdentity_RefusesTheNextExchangeAndTheUnexpiredToken_WithIdentityRevoked()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, _) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        var created = await AgentTestHarness.CreateIdentityAsync(client, org, pool, cancellationToken: Token);
        using var key = AgentTestHarness.ImportKey(created.Bundle);
        var token = await AgentTestHarness.TokenAsync(client, AgentTestHarness.SignAssertion(key, created.Id, clock.GetUtcNow()), Token);

        using var delete = await AgentTestHarness.SendAsync(
            client, HttpMethod.Delete, $"/v1/service-identities/{created.Id:D}", cancellationToken: Token);
        delete.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var nextAssertion = AgentTestHarness.SignAssertion(key, created.Id, clock.GetUtcNow());
        using var exchange = await AgentTestHarness.ExchangeAsync(client, nextAssertion, cancellationToken: Token);
        var exchangeRefusal = await AgentTestHarness.RefusalAsync(exchange, Token);
        exchangeRefusal.Status.ShouldBe(HttpStatusCode.Unauthorized);
        exchangeRefusal.Code.ShouldBe("identity_revoked");

        using var tenant = await AgentTestHarness.SendAsync(
            client, HttpMethod.Get, $"/v1/orgs/{org:D}/service-identities?limit=1", bearer: token.Token, cancellationToken: Token);
        var tokenRefusal = await AgentTestHarness.RefusalAsync(tenant, Token);
        tokenRefusal.Status.ShouldBe(HttpStatusCode.Unauthorized);
        tokenRefusal.Code.ShouldBe("identity_revoked");

        // A caller without the key learns nothing about the revocation: the generic refusal.
        using var wrongKey = ECDsaOther();
        using var foreign = await AgentTestHarness.ExchangeAsync(
            client, AgentTestHarness.SignAssertion(wrongKey, created.Id, clock.GetUtcNow()), cancellationToken: Token);
        var foreignRefusal = await AgentTestHarness.RefusalAsync(foreign, Token);
        foreignRefusal.Status.ShouldBe(HttpStatusCode.Unauthorized);
        foreignRefusal.Code.ShouldBe("unauthenticated");

        // Revoking again is a no-op that writes no second audit row.
        using var again = await AgentTestHarness.SendAsync(
            client, HttpMethod.Delete, $"/v1/service-identities/{created.Id:D}", cancellationToken: Token);
        again.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var revokeAudit = await AgentTestHarness.ScalarAsync<long>(
            Fixture,
            "select count(*) from public.audit_log where org_id = @org and action = 'service_identity.revoke'",
            Token, ("org", org));
        revokeAudit.ShouldBe(1);

        // The list shows the revoked state.
        using var list = await AgentTestHarness.SendAsync(
            client, HttpMethod.Get, $"/v1/orgs/{org:D}/service-identities?limit=50", cancellationToken: Token);
        var listed = JsonSerializer.Deserialize<ServiceIdentityListResponse>(
            await list.Content.ReadAsStringAsync(Token), AgentTestHarness.Json)!;
        listed.Items.Single(item => item.Id == created.Id).Status.ShouldBe("revoked");
    }

    [Fact]
    public async Task ExpiredIdentity_RefusesTheUnexpiredTokenAndTheNextExchange_WithIdentityExpired()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, _) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        var expiresAt = AgentTestHarness.FixedNow.AddMinutes(10);
        var created = await AgentTestHarness.CreateIdentityAsync(client, org, pool, "short-lived", expiresAt, Token);
        using var key = AgentTestHarness.ImportKey(created.Bundle);
        var token = await AgentTestHarness.TokenAsync(client, AgentTestHarness.SignAssertion(key, created.Id, clock.GetUtcNow()), Token);
        token.ExpiresAt.ShouldBe(AgentTestHarness.FixedNow.AddMinutes(15));

        // Past the identity's expiry, the token (15 minutes of life) is still unexpired.
        clock.Advance(TimeSpan.FromMinutes(11));

        using var tenant = await AgentTestHarness.SendAsync(
            client, HttpMethod.Get, $"/v1/orgs/{org:D}/service-identities?limit=1", bearer: token.Token, cancellationToken: Token);
        var tokenRefusal = await AgentTestHarness.RefusalAsync(tenant, Token);
        tokenRefusal.Status.ShouldBe(HttpStatusCode.Unauthorized);
        tokenRefusal.Code.ShouldBe("identity_expired");

        var fresh = AgentTestHarness.SignAssertion(key, created.Id, clock.GetUtcNow());
        using var exchange = await AgentTestHarness.ExchangeAsync(client, fresh, cancellationToken: Token);
        var exchangeRefusal = await AgentTestHarness.RefusalAsync(exchange, Token);
        exchangeRefusal.Status.ShouldBe(HttpStatusCode.Unauthorized);
        exchangeRefusal.Code.ShouldBe("identity_expired");
    }

    private static System.Security.Cryptography.ECDsa ECDsaOther()
    {
        var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        return key;
    }
}
