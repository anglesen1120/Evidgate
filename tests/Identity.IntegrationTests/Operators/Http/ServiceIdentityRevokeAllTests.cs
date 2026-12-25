using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Sessions.Http;
using Evidgate.Testing;
using Identity.IntegrationTests.Agents;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The operator command that cuts off every agent identity of one organization: each live identity of that
/// organization is refused on the next call of every agent route and at exchange, another organization keeps
/// working, a repeat answers 0, and one accepted call writes one tenant audit row and one platform trail row while
/// a refusal writes nothing.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ServiceIdentityRevokeAllTests(DatabaseFixture fixture)
{
    private const string AuditAction = "service_identity.revoke_all";
    private const string Reason = "compromised agent key";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Revoke_all_revokes_every_identity_of_the_org_and_refuses_each_on_every_agent_route_and_exchange()
    {
        await using var world = await CreateWorldAsync();
        var pool = await AgentTestHarness.SeedPoolAsync(fixture, world.Org, Token);
        var at = world.Host.Clock.GetUtcNow();
        using var active = await CreateIdentityAsync(world, world.Admin, pool, "active", at.AddDays(30));
        using var expired = await CreateIdentityAsync(world, world.Admin, pool, "expired", at.AddMinutes(5));
        using var old = await CreateIdentityAsync(world, world.Admin, pool, "rotating-old", at.AddDays(30));
        using var replacement = await CreateIdentityAsync(world, world.Admin, pool, "rotating-new", at.AddDays(30));
        await LinkRotationAsync(world, old.Id, replacement.Id, at.AddMinutes(30));
        world.Host.Clock.Advance(TimeSpan.FromMinutes(10));

        using var response = await RevokeAsync(world, world.Org, ReasonBody(Reason), world.Signed);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await RevokedAsync(response)).ShouldBe(4, "active, expired and both rotating identities are revoked");
        (await world.RevokedCountAsync(world.Org)).ShouldBe(4L);

        foreach (var identity in new[] { active, expired, old, replacement })
        {
            await AssertRevokedAsync(world, identity);
        }
    }

    [Fact]
    public async Task Revoke_all_revokes_only_the_named_org_and_another_orgs_identity_keeps_working()
    {
        await using var world = await CreateWorldAsync();
        var pool = await AgentTestHarness.SeedPoolAsync(fixture, world.Org, Token);
        var otherPool = await AgentTestHarness.SeedPoolAsync(fixture, world.OtherOrg, Token);
        var at = world.Host.Clock.GetUtcNow();
        using var mine = await CreateIdentityAsync(world, world.Admin, pool, "mine", at.AddDays(30));
        using var theirs = await CreateIdentityAsync(world, world.OtherAdmin, otherPool, "theirs", at.AddDays(30));

        using var response = await RevokeAsync(world, world.Org, ReasonBody(Reason), world.Signed);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await RevokedAsync(response)).ShouldBe(1);
        (await world.RevokedCountAsync(world.Org)).ShouldBe(1L);
        (await world.RevokedCountAsync(world.OtherOrg)).ShouldBe(
            0L, "another organization's identities are never revoked");

        await AssertRevokedAsync(world, mine);
        var answers = await AgentRouteProbe.CallEveryAgentRouteAsync(world.TenantClient, theirs.Token, Token);
        answers.ShouldAllBe(answer =>
            answer.Status != HttpStatusCode.Unauthorized && answer.Code != "identity_revoked");
        var exchanged = await AgentTestHarness.TokenAsync(world.TenantClient, theirs.FreshAssertion(world), Token);
        exchanged.Token.ShouldNotBeNullOrEmpty();

        using var second = await RevokeAsync(world, world.OtherOrg, ReasonBody("second org"), world.Signed);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await RevokedAsync(second)).ShouldBe(1, "the other organization was live until its own command");
    }

    [Fact]
    public async Task Repeat_answers_zero_and_each_accepted_call_writes_one_tenant_row_and_one_platform_row()
    {
        await using var world = await CreateWorldAsync();
        var pool = await AgentTestHarness.SeedPoolAsync(fixture, world.Org, Token);
        var at = world.Host.Clock.GetUtcNow();
        using var first = await CreateIdentityAsync(world, world.Admin, pool, "first", at.AddDays(30));
        using var second = await CreateIdentityAsync(world, world.Admin, pool, "second", at.AddDays(30));
        var longReason = new string('r', 500);
        var requestOne = "revoke-all-" + Guid.CreateVersion7().ToString("N");
        var requestTwo = "revoke-all-" + Guid.CreateVersion7().ToString("N");
        using var one = await RevokeAsync(world, world.Org, ReasonBody(longReason), world.Signed, requestOne);
        one.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await RevokedAsync(one)).ShouldBe(2);
        using var two = await RevokeAsync(world, world.Org, ReasonBody("  second sweep  "), world.Signed, requestTwo);
        two.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await RevokedAsync(two)).ShouldBe(0, "a repeat revokes nothing");

        var tenantRows = await world.QueryAsync(
            """
            select actor_type, actor_id, coalesce(object_type, ''), coalesce(object_id, ''),
                   metadata->>'revoked_count',
                   (select string_agg(e.k, ',' order by e.k) from jsonb_object_keys(metadata) as e(k)),
                   metadata::text,
                   coalesce(request_id, '')
              from public.audit_log
             where org_id = @org and action = @action
             order by seq
            """,
            ("org", world.Org), ("action", AuditAction));
        tenantRows.Count.ShouldBe(2, "exactly one tenant audit row per accepted call");
        var expectedCounts = new[] { "2", "0" };
        var expectedRequests = new[] { requestOne, requestTwo };
        for (var i = 0; i < tenantRows.Count; i++)
        {
            var row = tenantRows[i];
            row[0].ShouldBe("platform_operator");
            row[1].ShouldBe(world.OperatorId.ToString("D"));
            row[2].ShouldBe("organization");
            row[3].ShouldBe(world.Org.ToString("D"));
            row[4].ShouldBe(expectedCounts[i]);
            row[5].ShouldBe("revoked_count", "only the count: no reason and no operator name in the tenant row");
            row[6].ShouldNotContain(longReason);
            row[6].ShouldNotContain("second sweep");
            row[6].ShouldNotContain(world.Subject);
            row[6].ShouldNotContain(world.OperatorId.ToString("D"));
            row[7].ShouldBe(expectedRequests[i]);
        }
        var platformRows = await world.QueryAsync(
            """
            select action, coalesce(operator_id::text, ''), coalesce(target_org_id::text, ''), coalesce(reason, ''),
                   coalesce(row_count::text, ''), coalesce(request_id, ''), coalesce(actor::text, '')
              from public.platform_operator_audit
             where target_org_id = @org and action = @action
            """,
            ("org", world.Org), ("action", AuditAction));
        platformRows.Count.ShouldBe(2);
        AssertPlatformRow(platformRows.Single(row => row[3] == longReason), world, "2", requestOne);
        AssertPlatformRow(platformRows.Single(row => row[3] == "second sweep"), world, "0", requestTwo);
    }

    [Fact]
    public async Task Refused_calls_write_nothing_and_unknown_org_answers_not_found()
    {
        await using var world = await CreateWorldAsync();
        var pool = await AgentTestHarness.SeedPoolAsync(fixture, world.Org, Token);
        var at = world.Host.Clock.GetUtcNow();
        using var live = await CreateIdentityAsync(world, world.Admin, pool, "target", at.AddDays(30));
        var credentials = await OperatorHttpTenantCredentials.MintAsync(
            world.TenantClient, world.Admin, at.AddDays(180));

        await AssertCredentialRefusalsAsync(world, live, credentials);
        await AssertOperatorStateRefusalsAsync(world);
        await AssertInvalidBodiesAsync(world);

        var unknownOrg = Guid.CreateVersion7();
        using (var unknown = await RevokeAsync(world, unknownOrg, ReasonBody(Reason), world.Signed))
        {
            await AssertRefusalAsync(unknown, HttpStatusCode.NotFound, "not_found");
        }

        // The database is shared with the class's other tests, so count only this world's organizations.
        var orgs = new[] { world.Org, world.OtherOrg, unknownOrg };

        (await world.RevokedCountAsync(world.Org)).ShouldBe(0L, "no refused call revoked an identity");
        (await world.ScalarAsync<long>(
            "select count(*) from public.audit_log where action = @action and org_id = any(@orgs)",
            ("action", AuditAction), ("orgs", orgs)))
            .ShouldBe(0L, "no refused call wrote a tenant audit row");
        (await world.ScalarAsync<long>(
            "select count(*) from public.platform_operator_audit where action = @action and target_org_id = any(@orgs)",
            ("action", AuditAction), ("orgs", orgs)))
            .ShouldBe(0L, "no refused call wrote a platform trail row");

        using var accepted = await RevokeAsync(world, world.Org, ReasonBody(Reason), world.Signed);
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await RevokedAsync(accepted)).ShouldBe(1, "a fresh signed operator succeeds in the same world");
    }

    private static async Task AssertCredentialRefusalsAsync(
        RevokeWorld world, CreatedIdentity live, OperatorHttpTenantCredentials.MintedCredentials credentials)
    {
        using (var anonymous = await SendAnonymousAsync(world, world.Org, ReasonBody(Reason)))
        {
            await AssertRefusalAsync(anonymous, HttpStatusCode.Unauthorized, "unauthenticated");
        }

        using (var tenantCookie = await SendAnonymousAsync(
            world, world.Org, ReasonBody(Reason),
            ("Cookie", SessionCookieNames.Session + "=" + world.Admin.SessionCookie)))
        {
            await AssertRefusalAsync(tenantCookie, HttpStatusCode.Unauthorized, "unauthenticated");
        }

        using (var apiToken = await SendAnonymousAsync(
            world, world.Org, ReasonBody(Reason), ("Authorization", "Bearer " + credentials.ApiToken)))
        {
            await AssertRefusalAsync(apiToken, HttpStatusCode.Unauthorized, "unauthenticated");
        }

        using var agentToken = await SendAnonymousAsync(
            world, world.Org, ReasonBody(Reason), ("Authorization", "Bearer " + live.Token));
        await AssertRefusalAsync(agentToken, HttpStatusCode.Unauthorized, "unauthenticated");
    }

    private static async Task AssertOperatorStateRefusalsAsync(RevokeWorld world)
    {
        var (oldSigned, oldSubject) = await SignInOperatorAsync(world);
        await OperatorSignInAge.AgeAsync(world.Host, oldSubject, TimeSpan.FromMinutes(16));
        using (var old = await RevokeAsync(world, world.Org, ReasonBody(Reason), oldSigned))
        {
            await AssertRefusalAsync(old, HttpStatusCode.Forbidden, "sign_in_required");
        }

        var (disabledSigned, disabledSubject) = await SignInOperatorAsync(world);
        await world.Host.DisableOperatorAsync(disabledSubject);
        using var disabled = await RevokeAsync(world, world.Org, ReasonBody(Reason), disabledSigned);
        await AssertRefusalAsync(disabled, HttpStatusCode.Unauthorized, "unauthenticated");
    }

    private static async Task AssertInvalidBodiesAsync(RevokeWorld world)
    {
        foreach (var body in new[]
        {
            "{}",
            ReasonBody(null),
            ReasonBody("   "),
            ReasonBody(new string('a', 501)),
            ReasonBody("bad\u0007reason"),
            """{"reason":"ok","extra":1}""",
        })
        {
            using var invalid = await RevokeAsync(world, world.Org, body, world.Signed);
            await AssertRefusalAsync(invalid, HttpStatusCode.BadRequest, "request_invalid");
        }
    }

    private async Task<RevokeWorld> CreateWorldAsync()
    {
        var (org, project) = await fixture.SeedProjectAsync(cancellationToken: Token);
        var (otherOrg, otherProject) = await fixture.SeedProjectAsync(cancellationToken: Token);
        var now = DateTimeOffset.UtcNow;
        var host = new OperatorHttpTestHost(
            fixture,
            tenantSurface: true,
            clockStart: now,
            assuranceCheckedOn: now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var subject = "operator-" + Guid.CreateVersion7().ToString("N");
        await host.SeedOperatorAsync(subject);
        var operatorClient = host.CreateOperatorClient();
        var signed = await host.SignInAsync(operatorClient, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        var tenantClient = host.CreateTenantClient();
        var admin = await host.SignInMemberAsync(tenantClient, org, project, "tenant_admin");
        using var otherTenantClient = host.CreateTenantClient();
        var otherAdmin = await host.SignInMemberAsync(otherTenantClient, otherOrg, otherProject, "tenant_admin");
        return new RevokeWorld(
            fixture, host, operatorClient, tenantClient, signed, subject, operatorId, org, admin, otherOrg, otherAdmin);
    }

    private static async Task<(SignedInOperator Signed, string Subject)> SignInOperatorAsync(RevokeWorld world)
    {
        var subject = "operator-" + Guid.CreateVersion7().ToString("N");
        await world.Host.SeedOperatorAsync(subject);
        using var client = world.Host.CreateOperatorClient();
        return (await world.Host.SignInAsync(client, subject), subject);
    }

    private static async Task<CreatedIdentity> CreateIdentityAsync(
        RevokeWorld world, TenantSession admin, Guid pool, string name, DateTimeOffset expiresAt)
    {
        var body = new JsonObject
        {
            ["name"] = name,
            ["pool_id"] = pool.ToString("D"),
            ["expires_at"] = expiresAt.ToString("O", CultureInfo.InvariantCulture),
        }.ToJsonString();
        using var request = OperatorHttpTenantCredentials.Request(
            HttpMethod.Post, $"/v1/orgs/{admin.OrgId:D}/service-identities", admin, body, mutation: true);
        using var response = await world.TenantClient.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        var created = JsonSerializer.Deserialize<ServiceIdentityCreatedResponse>(text, AgentTestHarness.Json)!;
        var key = AgentTestHarness.ImportKey(created.Bundle);
        var token = await AgentTestHarness.TokenAsync(
            world.TenantClient, AgentTestHarness.SignAssertion(key, created.Id, world.Host.Clock.GetUtcNow()), Token);
        return new CreatedIdentity(created.Id, key, token.Token);
    }

    private static async Task LinkRotationAsync(RevokeWorld world, Guid oldId, Guid newId, DateTimeOffset endsAt)
    {
        await world.Host.ExecuteOwnerSqlAsync(
            """
            update public.service_identity
               set rotated_to_id = @new_id, rotation_ends_at = @ends
             where id = @old_id and org_id = @org and revoked_at is null
            """,
            ("new_id", newId), ("ends", endsAt), ("old_id", oldId), ("org", world.Org));
        (await world.ScalarAsync<long>(
            "select count(*) from public.service_identity where id = @old_id and rotated_to_id = @new_id",
            ("old_id", oldId), ("new_id", newId)))
            .ShouldBe(1L, "the rotation link must be written before the command runs");
    }

    private static async Task AssertRevokedAsync(RevokeWorld world, CreatedIdentity identity)
    {
        var answers = await AgentRouteProbe.CallEveryAgentRouteAsync(world.TenantClient, identity.Token, Token);
        answers.Count.ShouldBe(AgentRouteProbe.RouteCount);
        foreach (var (route, status, code) in answers)
        {
            status.ShouldBe(HttpStatusCode.Unauthorized, $"{route} must refuse the revoked identity");
            code.ShouldBe("identity_revoked", route);
        }

        using var exchange = await AgentTestHarness.ExchangeAsync(
            world.TenantClient, identity.FreshAssertion(world), cancellationToken: Token);
        await AssertRefusalAsync(exchange, HttpStatusCode.Unauthorized, "identity_revoked");
    }

    private static void AssertPlatformRow(
        string[] row, RevokeWorld world, string expectedCount, string expectedRequest)
    {
        row[0].ShouldBe(AuditAction);
        row[1].ShouldBe(world.OperatorId.ToString("D"));
        row[2].ShouldBe(world.Org.ToString("D"));
        row[4].ShouldBe(expectedCount);
        row[5].ShouldBe(expectedRequest);
        row[6].ShouldBe(world.OperatorId.ToString("D"));
    }

    private static string RevokePath(Guid orgId) =>
        $"/internal/operator/orgs/{orgId:D}/service-identities/revoke-all";

    private static string ReasonBody(string? reason) =>
        new JsonObject { ["reason"] = reason }.ToJsonString();

    private static Task<HttpResponseMessage> RevokeAsync(
        RevokeWorld world, Guid orgId, string body, SignedInOperator? signed, string? requestId = null) =>
        SendPostAsync(world.OperatorClient, RevokePath(orgId), signed, body, requestId);

    private static async Task<HttpResponseMessage> SendPostAsync(
        HttpClient client,
        string path,
        SignedInOperator? signed,
        string? json,
        string? requestId = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (signed is not null)
        {
            request.Headers.Add("Cookie", signed.CookieHeader);
            request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
            request.Headers.Add("X-XSRF-TOKEN", signed.XsrfToken);
        }

        if (requestId is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Request-Id", requestId);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return await client.SendAsync(request, Token);
    }

    private static async Task<HttpResponseMessage> SendAnonymousAsync(
        RevokeWorld world, Guid orgId, string body, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, RevokePath(orgId))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Origin", OperatorHttpTestHost.Origin);
        foreach (var (name, value) in headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return await world.OperatorClient.SendAsync(request, Token);
    }

    private static async Task<int> RevokedAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        return body.RootElement.GetProperty("revoked").GetInt32();
    }

    private static async Task AssertRefusalAsync(
        HttpResponseMessage response, HttpStatusCode expectedStatus, string expectedCode)
    {
        var refusal = await AgentTestHarness.RefusalAsync(response, Token);
        refusal.Status.ShouldBe(expectedStatus);
        refusal.Code.ShouldBe(expectedCode);
    }

    private sealed class CreatedIdentity(Guid id, ECDsa key, string token) : IDisposable
    {
        internal Guid Id { get; } = id;

        internal string Token { get; } = token;

        private ECDsa Key { get; } = key;

        internal string FreshAssertion(RevokeWorld world) =>
            AgentTestHarness.SignAssertion(Key, Id, world.Host.Clock.GetUtcNow());

        public void Dispose() => Key.Dispose();
    }

    private sealed class RevokeWorld(
        DatabaseFixture fixture,
        OperatorHttpTestHost host,
        HttpClient operatorClient,
        HttpClient tenantClient,
        SignedInOperator signed,
        string subject,
        Guid operatorId,
        Guid org,
        TenantSession admin,
        Guid otherOrg,
        TenantSession otherAdmin) : IAsyncDisposable
    {
        internal DatabaseFixture Fixture => fixture;

        internal OperatorHttpTestHost Host => host;

        internal HttpClient OperatorClient => operatorClient;

        internal HttpClient TenantClient => tenantClient;

        internal SignedInOperator Signed => signed;

        internal string Subject => subject;

        internal Guid OperatorId => operatorId;

        internal Guid Org => org;

        internal TenantSession Admin => admin;

        internal Guid OtherOrg => otherOrg;

        internal TenantSession OtherAdmin => otherAdmin;

        internal Task<long> RevokedCountAsync(Guid orgId) => ScalarAsync<long>(
            "select count(*) from public.service_identity where org_id = @org and revoked_at is not null",
            ("org", orgId));

        internal async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] values)
        {
            await using var connection = new NpgsqlConnection(Fixture.OwnerConnectionString);
            await connection.OpenAsync(Token);
            await using var command = new NpgsqlCommand(sql, connection);
            foreach (var (name, value) in values)
            {
                command.Parameters.AddWithValue(name, value);
            }

            var result = await command.ExecuteScalarAsync(Token);
            return (T)Convert.ChangeType(result!, typeof(T), CultureInfo.InvariantCulture);
        }

        internal async Task<List<string[]>> QueryAsync(string sql, params (string Name, object Value)[] values)
        {
            await using var connection = new NpgsqlConnection(Fixture.OwnerConnectionString);
            await connection.OpenAsync(Token);
            await using var command = new NpgsqlCommand(sql, connection);
            foreach (var (name, value) in values)
            {
                command.Parameters.AddWithValue(name, value);
            }

            await using var reader = await command.ExecuteReaderAsync(Token);
            var rows = new List<string[]>();
            while (await reader.ReadAsync(Token))
            {
                var row = new string[reader.FieldCount];
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    row[i] = await reader.IsDBNullAsync(i, Token)
                        ? string.Empty
                        : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? string.Empty;
                }

                rows.Add(row);
            }

            return rows;
        }

        public async ValueTask DisposeAsync()
        {
            OperatorClient.Dispose();
            TenantClient.Dispose();
            await Host.DisposeAsync();
        }
    }
}
