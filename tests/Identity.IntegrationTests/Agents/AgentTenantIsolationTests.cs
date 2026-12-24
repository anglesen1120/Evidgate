using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Agents;

/// <summary>
/// One organization never sees another's identities or pools: the list is scoped, a foreign revoke is 404 (and
/// leaves the row alone), a foreign pool is 404 on create, and the composite foreign key refuses a row written
/// directly for another organization's pool.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AgentTenantIsolationTests(DatabaseFixture fixture) : CatalogueTestBase(fixture)
{
    private static readonly CiKeyMaterial Keys = CiKeyMaterial.Create();

    [Fact]
    public async Task AnotherOrgsIdentityAndPool_AreInvisibleOnEveryRoute_AndRefusedByTheForeignKey()
    {
        var (orgA, projectA) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (orgB, projectB) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (adminA, membershipsA) = await AgentTestHarness.SeedAdminAsync(Fixture, orgA, Token);
        var (_, membershipsB) = await AgentTestHarness.SeedAdminAsync(Fixture, orgB, Token);
        var poolA = await AgentTestHarness.SeedPoolAsync(Fixture, orgA, Token);
        var poolB = await AgentTestHarness.SeedPoolAsync(Fixture, orgB, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, orgA, projectA, adminA, clock);
        using var client = host.CreateClient();

        var mine = await AgentTestHarness.CreateIdentityAsync(client, orgA, poolA, "org-a identity", cancellationToken: Token);
        var theirs = await AgentTestHarness.SeedIdentityAsync(
            Fixture, orgB, poolB, membershipsB, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30), cancellationToken: Token);

        // The list shows only the caller's organization.
        using var list = await AgentTestHarness.SendAsync(
            client, HttpMethod.Get, $"/v1/orgs/{orgA:D}/service-identities?limit=50", cancellationToken: Token);
        var listBody = await list.Content.ReadAsStringAsync(Token);
        list.StatusCode.ShouldBe(HttpStatusCode.OK, listBody);
        var listed = JsonSerializer.Deserialize<ServiceIdentityListResponse>(listBody, AgentTestHarness.Json)!;
        listed.Items.Select(item => item.Id).ToArray().ShouldBe(new[] { mine.Id });
        listBody.ShouldNotContain(theirs.ToString("D"));

        // Revoking the other organization's identity answers 404 and leaves its row untouched.
        using var revoke = await AgentTestHarness.SendAsync(
            client, HttpMethod.Delete, $"/v1/service-identities/{theirs:D}", cancellationToken: Token);
        var revokeBody = await AgentTestHarness.RefusalAsync(revoke, Token);
        revokeBody.Status.ShouldBe(HttpStatusCode.NotFound);
        revokeBody.Code.ShouldBe("not_found");
        var stillActive = await AgentTestHarness.ScalarAsync<long>(
            Fixture,
            "select count(*) from public.service_identity where id = @id and revoked_at is null",
            Token, ("id", theirs));
        stillActive.ShouldBe(1, "the foreign revoke changed nothing");

        // Creating with the other organization's pool answers 404.
        using var create = await AgentTestHarness.SendAsync(
            client, HttpMethod.Post, $"/v1/orgs/{orgA:D}/service-identities",
            new JsonObject { ["name"] = "pool thief", ["pool_id"] = poolB.ToString("D") },
            cancellationToken: Token);
        var createBody = await AgentTestHarness.RefusalAsync(create, Token);
        createBody.Status.ShouldBe(HttpStatusCode.NotFound);
        createBody.Code.ShouldBe("not_found");
        var identitiesInA = await AgentTestHarness.ScalarAsync<long>(
            Fixture, "select count(*) from public.service_identity where org_id = @org", Token, ("org", orgA));
        identitiesInA.ShouldBe(1, "the refused create wrote no row");

        // The composite key refuses a row for org A that names org B's pool, even written as the owner.
        var exception = await Should.ThrowAsync<PostgresException>(() => AgentTestHarness.ExecuteAsync(
            Fixture,
            """
            insert into public.service_identity
                (id, org_id, pool_id, name, public_key, expires_at, created_by, created_at)
            values (@id, @org, @pool, 'cross-org', @key, now() + interval '30 days', @created_by, now())
            """,
            Token,
            ("id", Guid.CreateVersion7()),
            ("org", orgA),
            ("pool", poolB),
            ("key", new byte[91]),
            ("created_by", membershipsA)));
        exception.SqlState.ShouldBe("23503");
        exception.ConstraintName.ShouldBe("service_identity_pool_fk");

        // Control: the same insert with org A's own pool succeeds, so the refusal is the pair and not the shape.
        var own = await AgentTestHarness.SeedIdentityAsync(
            Fixture, orgA, poolA, membershipsA, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30), cancellationToken: Token);
        own.ShouldNotBe(Guid.Empty);
        _ = orgB;
        _ = projectB;
    }
}
