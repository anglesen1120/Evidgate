using System.Net;
using System.Text.Json.Nodes;
using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Agents;

/// <summary>
/// The rules the table itself enforces: nothing un-revokes or rewrites an identity's key, pool or organization; the
/// active cap holds under two concurrent creates and counts only active rows; expiry and name validation refuse
/// before any row is written; a lone surrogate body is refused, not a 500; and the purge removes only assertion ids
/// more than a day past expiry.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AgentIdentityRulesTests(DatabaseFixture fixture) : CatalogueTestBase(fixture)
{
    private static readonly CiKeyMaterial Keys = CiKeyMaterial.Create();

    [Fact]
    public async Task Trigger_RefusesRewritingKeyPoolOrOrganization_AndUnRevoking()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, membership) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var otherPool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var activePublicKey = new byte[91];
        var activeExpires = DateTimeOffset.UtcNow.AddDays(30);
        var active = await AgentTestHarness.SeedIdentityAsync(
            Fixture, org, pool, membership, DateTimeOffset.UtcNow, activeExpires, cancellationToken: Token);
        var revoked = await AgentTestHarness.SeedIdentityAsync(
            Fixture, org, pool, membership, DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(28),
            DateTimeOffset.UtcNow.AddHours(-1), Token);
        _ = admin;

        await ShouldRefuseAsync(
            "update public.service_identity set public_key = @value where id = @id",
            [("value", Enumerable.Repeat((byte)1, 91).ToArray()), ("id", active)], "service_identity_immutable");
        await ShouldRefuseAsync(
            "update public.service_identity set pool_id = @value where id = @id",
            [("value", otherPool), ("id", active)], "service_identity_immutable");
        await ShouldRefuseAsync(
            "update public.service_identity set org_id = @value where id = @id",
            [("value", Guid.CreateVersion7()), ("id", active)], "service_identity_immutable");
        await ShouldRefuseAsync(
            "update public.service_identity set expires_at = @value where id = @id",
            [("value", DateTimeOffset.UtcNow.AddDays(100)), ("id", active)], "service_identity_immutable");
        await ShouldRefuseAsync(
            "update public.service_identity set revoked_at = null where id = @id",
            [("id", revoked)], "service_identity_revoked_final");

        // The app role's own un-revoke hits the same guard, and its column grants refuse key, pool, organization
        // and expiry rewrites; neither path changes a seed row.
        await ShouldRefuseAsAppAsync(
            org, revoked, "revoked_at = null", null, "23514", "service_identity_revoked_final");
        foreach (var (column, value) in new (string Column, object Value)[]
        {
            ("public_key", Enumerable.Repeat((byte)2, 91).ToArray()),
            ("pool_id", otherPool),
            ("org_id", Guid.CreateVersion7()),
            ("expires_at", DateTimeOffset.UtcNow.AddDays(100)),
        })
        {
            await ShouldRefuseAsAppAsync(org, active, column + " = @value", value, null, null);
        }

        var activeUnchanged = await AgentTestHarness.ScalarAsync<long>(
            Fixture,
            """
            select count(*) from public.service_identity
             where id = @id and public_key = @key and pool_id = @pool and org_id = @org
               and revoked_at is null and expires_at = @expires
            """,
            Token,
            ("id", active),
            ("key", activePublicKey),
            ("pool", pool),
            ("org", org),
            ("expires", activeExpires));
        activeUnchanged.ShouldBe(1, "refused rewrites leave the active identity unchanged");
        var stillRevoked = await AgentTestHarness.ScalarAsync<long>(
            Fixture,
            "select count(*) from public.service_identity where id = @id and revoked_at is not null",
            Token, ("id", revoked));
        stillRevoked.ShouldBe(1, "the refused un-revoke leaves the identity revoked");
        _ = project;
    }

    [Fact]
    public async Task ConcurrentCreatesAt199Active_YieldOneSuccess_ThenTheCapRefuses()
    {
        var (org, project, admin, membership, pool) = await SeedOrgAsync();
        await AgentTestHarness.SeedActiveIdentitiesAsync(Fixture, org, pool, membership, 199, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        var attempts = await Task.WhenAll(Enumerable.Range(0, 2).Select(index => CreateStatusAsync(client, org, pool, $"race-{index}", Token)));
        attempts.Count(status => status == HttpStatusCode.OK).ShouldBe(1, "the advisory lock lets one of the two creates pass");
        var refused = attempts.Single(status => status != HttpStatusCode.OK);
        refused.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var active = await AgentTestHarness.ScalarAsync<long>(
            Fixture,
            "select count(*) from public.service_identity where org_id = @org and revoked_at is null and expires_at > @now",
            Token, ("org", org), ("now", AgentTestHarness.FixedNow));
        active.ShouldBe(200);

        using var over = await AgentTestHarness.SendAsync(
            client, HttpMethod.Post, $"/v1/orgs/{org:D}/service-identities",
            new JsonObject { ["name"] = "one too many", ["pool_id"] = pool.ToString("D") },
            cancellationToken: Token);
        var body = await over.Content.ReadAsStringAsync(Token);
        over.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, body);
        body.ShouldContain("too_many_identities", Case.Sensitive);
    }

    [Fact]
    public async Task RevokedOrExpiredIdentities_DoNotCountTowardTheCap()
    {
        var (org, project, admin, membership, pool) = await SeedOrgAsync();
        await AgentTestHarness.SeedActiveIdentitiesAsync(Fixture, org, pool, membership, 199, Token);
        await AgentTestHarness.ExecuteAsync(
            Fixture,
            """
            insert into public.service_identity
                (id, org_id, pool_id, name, public_key, expires_at, revoked_at, created_by, created_at)
            select gen_random_uuid(), @org, @pool, 'expired-' || i, @key, @now - interval '1 hour',
                   null, @created_by, @now - interval '2 days'
              from generate_series(1, 3) i
            union all
            select gen_random_uuid(), @org, @pool, 'revoked-' || i, @key, @now + interval '30 days',
                   @now - interval '1 hour', @created_by, @now - interval '2 days'
              from generate_series(1, 3) i
            """,
            Token,
            ("org", org), ("pool", pool), ("key", new byte[91]), ("created_by", membership),
            ("now", AgentTestHarness.FixedNow));
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        using var create = await AgentTestHarness.SendAsync(
            client, HttpMethod.Post, $"/v1/orgs/{org:D}/service-identities",
            new JsonObject { ["name"] = "fits", ["pool_id"] = pool.ToString("D") },
            cancellationToken: Token);
        var body = await create.Content.ReadAsStringAsync(Token);
        create.StatusCode.ShouldBe(HttpStatusCode.OK, "an expired or revoked identity is not active: {0}" + body);
    }

    [Theory]
    [InlineData("past")]
    [InlineData("out-of-range")]
    public async Task ExpiryOutsideTheWindow_Is422WithTheNamedReason(string kind)
    {
        var (org, project, admin, _, pool) = await SeedOrgAsync();
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        var expiresAt = kind == "past" ? AgentTestHarness.FixedNow.AddSeconds(-1) : AgentTestHarness.FixedNow.AddDays(366);
        using var create = await AgentTestHarness.SendAsync(
            client, HttpMethod.Post, $"/v1/orgs/{org:D}/service-identities",
            new JsonObject
            {
                ["name"] = "bad expiry",
                ["pool_id"] = pool.ToString("D"),
                ["expires_at"] = expiresAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            },
            cancellationToken: Token);
        var body = await create.Content.ReadAsStringAsync(Token);
        create.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, body);
        body.ShouldContain("request_invalid", Case.Sensitive);
        body.ShouldContain("\"expires_at\"", Case.Sensitive);
        body.ShouldContain(kind == "past" ? "\"past\"" : "\"out_of_range\"", Case.Sensitive);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("line\nbreak")]
    [InlineData("121")]
    [InlineData("surrogate")]
    public async Task InvalidNameOrBody_Is4xxAndWritesNoRow(string kind)
    {
        var (org, project, admin, _, pool) = await SeedOrgAsync();
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        object body = kind switch
        {
            "121" => new JsonObject { ["name"] = new string('a', 121), ["pool_id"] = pool.ToString("D") },
            "surrogate" => "{\"name\":\"\\ud800\",\"pool_id\":\"" + pool.ToString("D") + "\"}",
            _ => new JsonObject { ["name"] = kind, ["pool_id"] = pool.ToString("D") },
        };

        using var create = await AgentTestHarness.SendAsync(
            client, HttpMethod.Post, $"/v1/orgs/{org:D}/service-identities", body, cancellationToken: Token);
        var text = await create.Content.ReadAsStringAsync(Token);
        ((int)create.StatusCode).ShouldBeInRange(400, 499, text);
        text.ShouldNotContain("request_failed", Case.Sensitive);
        var rows = await AgentTestHarness.ScalarAsync<long>(
            Fixture, "select count(*) from public.service_identity where org_id = @org", Token, ("org", org));
        rows.ShouldBe(0, "a refused create writes no row");
    }

    [Fact]
    public async Task Purge_DeletesOnlyAssertionIdsMoreThanADayPastExpiry()
    {
        var (org, _, _, membership, pool) = await SeedOrgAsync();
        var identity = await AgentTestHarness.SeedIdentityAsync(
            Fixture, org, pool, membership, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30), cancellationToken: Token);
        await AgentTestHarness.ExecuteAsync(
            Fixture,
            """
            insert into public.agent_token_issue (org_id, service_identity_id, assertion_id, expires_at)
            values (@org, @id, 'purge-old', now() - interval '25 hours'),
                   (@org, @id, 'purge-recent', now() - interval '23 hours'),
                   (@org, @id, 'purge-live', now() + interval '1 hour')
            """,
            Token, ("org", org), ("id", identity));

        var database = new NpgsqlConnectionStringBuilder(Fixture.AppConnectionString).Database!;
        await using (var connection = await Fixture.OpenSuperuserAsync(database, Token))
        {
            await using var role = new NpgsqlCommand("set role evidgate_worker_sched", connection);
            await role.ExecuteNonQueryAsync(Token);
            await using var purge = new NpgsqlCommand("select evidgate.purge_expired_agent_token_issue(10000)", connection);
            var removed = Convert.ToInt64(await purge.ExecuteScalarAsync(Token), System.Globalization.CultureInfo.InvariantCulture);
            removed.ShouldBeGreaterThanOrEqualTo(1);
            await using var reset = new NpgsqlCommand("reset role", connection);
            await reset.ExecuteNonQueryAsync(Token);

            var remaining = await AgentTestHarness.ScalarAsync<long>(
                Fixture,
                """
                select count(*) from public.agent_token_issue
                 where org_id = @org and service_identity_id = @id
                   and assertion_id in ('purge-recent', 'purge-live')
                """,
                Token, ("org", org), ("id", identity));
            remaining.ShouldBe(2, "the fresh and the 23-hour rows stay");
            var old = await AgentTestHarness.ScalarAsync<long>(
                Fixture,
                "select count(*) from public.agent_token_issue where org_id = @org and assertion_id = 'purge-old'",
                Token, ("org", org));
            old.ShouldBe(0, "the 25-hour row is purged");
        }
    }

    [Fact]
    public async Task Trigger_RefusesChangingARotation_AndRotatingARevokedIdentity()
    {
        var (org, _, _, membership, pool) = await SeedOrgAsync();
        var expires = DateTimeOffset.UtcNow.AddDays(30);
        var ids = new List<Guid>();
        for (var index = 0; index < 4; index++)
        {
            ids.Add(await AgentTestHarness.SeedIdentityAsync(
                Fixture, org, pool, membership, DateTimeOffset.UtcNow.AddDays(-1), expires,
                index == 3 ? DateTimeOffset.UtcNow.AddHours(-1) : null, Token));
        }

        var (rotated, successor, other, revoked) = (ids[0], ids[1], ids[2], ids[3]);
        const string Rotate =
            "update public.service_identity set rotated_to_id = @to, rotation_ends_at = now() + interval '1 hour' where id = @id";
        await AgentTestHarness.ExecuteAsync(Fixture, Rotate, Token, ("to", successor), ("id", rotated));

        await ShouldRefuseAsync(Rotate, [("to", other), ("id", rotated)], "service_identity_rotation_final");
        await ShouldRefuseAsync(
            "update public.service_identity set rotated_to_id = null, rotation_ends_at = null where id = @id",
            [("id", rotated)], "service_identity_rotation_final");
        await ShouldRefuseAsync(Rotate, [("to", other), ("id", revoked)], "service_identity_rotation_final");
        await ShouldRefuseAsAppAsync(
            org, rotated, "rotation_ends_at = now() + interval '2 days'", null, "23514", "service_identity_rotation_final");

        // The successor is a key within the organization: another organization's identity is not a target.
        var (foreignOrg, _, _, foreignMembership, foreignPool) = await SeedOrgAsync();
        var foreign = await AgentTestHarness.SeedIdentityAsync(
            Fixture, foreignOrg, foreignPool, foreignMembership, DateTimeOffset.UtcNow.AddDays(-1), expires,
            cancellationToken: Token);
        var crossOrg = await Should.ThrowAsync<PostgresException>(() =>
            AgentTestHarness.ExecuteAsync(Fixture, Rotate, Token, ("to", foreign), ("id", other)));
        crossOrg.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        crossOrg.ConstraintName.ShouldBe("service_identity_rotated_to_fk");
    }

    private async Task ShouldRefuseAsync(string sql, (string Name, object Value)[] values, string expectedText)
    {
        var exception = await Should.ThrowAsync<PostgresException>(() =>
            AgentTestHarness.ExecuteAsync(Fixture, sql, Token, values));
        exception.SqlState.ShouldBe("23514");
        exception.MessageText.ShouldContain(expectedText);
    }

    private async Task ShouldRefuseAsAppAsync(
        Guid org,
        Guid identityId,
        string assignment,
        object? value,
        string? expectedSqlState,
        string? expectedText)
    {
        await using var app = new NpgsqlConnection(Fixture.AppConnectionString);
        await app.OpenAsync(Token);
        await using var transaction = await app.BeginTransactionAsync(Token);
        await using (var scope = new NpgsqlCommand("select set_config('evidgate.org_id', @org, true)", app, transaction))
        {
            scope.Parameters.AddWithValue("org", org.ToString("D"));
            await scope.ExecuteScalarAsync(Token);
        }

        await using var update = new NpgsqlCommand(
            $"update public.service_identity set {assignment} where id = @id", app, transaction);
        update.Parameters.AddWithValue("id", identityId);
        if (value is not null)
        {
            update.Parameters.AddWithValue("value", value);
        }

        var exception = await Should.ThrowAsync<PostgresException>(() => update.ExecuteNonQueryAsync(Token));
        if (expectedSqlState is not null)
        {
            exception.SqlState.ShouldBe(expectedSqlState);
        }
        else
        {
            (exception.SqlState is "42501" or "23514").ShouldBeTrue(
                $"the app role refused the rewrite ({exception.SqlState})");
        }

        if (expectedText is not null)
        {
            exception.MessageText.ShouldContain(expectedText);
        }
    }

    private async Task<(Guid Org, Guid Project, Guid Admin, Guid Membership, Guid Pool)> SeedOrgAsync()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, membership) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        return (org, project, admin, membership, pool);
    }

    private static async Task<HttpStatusCode> CreateStatusAsync(
        HttpClient client,
        Guid org,
        Guid pool,
        string name,
        CancellationToken cancellationToken)
    {
        using var response = await AgentTestHarness.SendAsync(
            client, HttpMethod.Post, $"/v1/orgs/{org:D}/service-identities",
            new JsonObject { ["name"] = name, ["pool_id"] = pool.ToString("D") },
            cancellationToken: cancellationToken);
        await response.Content.ReadAsStringAsync(cancellationToken);

        return response.StatusCode;
    }
}
