using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Agents.AgentRotationCalls;

namespace Identity.IntegrationTests.Agents;

/// <summary>
/// Rotating an agent identity replaces its key while the old key keeps working until the overlap ends; once it ends
/// the old key is refused at the exchange and on every agent route, and the typed state refusals leave nothing written.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class AgentKeyRotationTests(DatabaseFixture fixture) : CatalogueTestBase(fixture)
{
    private static readonly CiKeyMaterial Keys = CiKeyMaterial.Create();

    private static readonly string[] ProbePermissions = ["run:read"];

    [Fact]
    public async Task Rotate_OldKeyWorksInsideOverlap_ThenBothExchangeAndEveryAgentRouteRefuseItAsExpired()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, _) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        var created = await AgentTestHarness.CreateIdentityAsync(client, org, pool, "rotating agent", cancellationToken: Token);
        using var oldKey = AgentTestHarness.ImportKey(created.Bundle);
        var oldToken = await AgentTestHarness.TokenAsync(
            client, AgentTestHarness.SignAssertion(oldKey, created.Id, clock.GetUtcNow()), Token);

        var (rotated, raw) = await RotateOkAsync(client, created.Id, 10, "rotate-overlap-ten", cancellationToken: Token);
        raw.ShouldContain("private_key", Case.Sensitive, "the first answer carries the new key");
        rotated.RotatedFromId.ShouldBe(created.Id);
        rotated.Id.ShouldNotBe(created.Id);
        rotated.PoolId.ShouldBe(pool);
        rotated.Name.ShouldBe("rotating agent");
        rotated.ExpiresAt.ShouldBe(AgentTestHarness.FixedNow.AddDays(90));
        rotated.RotationEndsAt.ShouldBe(AgentTestHarness.FixedNow.AddMinutes(10));
        rotated.Bundle.ShouldNotBeNull().IdentityId.ShouldBe(rotated.Id);
        using var newKey = AgentTestHarness.ImportKey(rotated.Bundle!);

        // Inside the overlap both keys exchange; the list names the old identity rotated and both fields are visible.
        await AgentTestHarness.TokenAsync(client, AgentTestHarness.SignAssertion(oldKey, created.Id, clock.GetUtcNow()), Token);
        await AgentTestHarness.TokenAsync(client, AgentTestHarness.SignAssertion(newKey, rotated.Id, clock.GetUtcNow()), Token);
        await AssertListedAsync(client, org, created.Id, "rotated", rotated.Id, rotated.RotationEndsAt);
        await AssertListedAsync(client, org, rotated.Id, "active", null, null);

        clock.Advance(TimeSpan.FromMinutes(11));

        var oldAssertion = await AgentTestHarness.ExchangeAsync(
            client, AgentTestHarness.SignAssertion(oldKey, created.Id, clock.GetUtcNow()), cancellationToken: Token);
        var (exchangeStatus, exchangeCode) = await CodeAsync(oldAssertion, Token);
        exchangeStatus.ShouldBe(HttpStatusCode.Unauthorized);
        exchangeCode.ShouldBe(ApiErrorCode.IdentityExpired);

        var answers = await AgentRouteProbe.CallEveryAgentRouteAsync(client, oldToken.Token, Token);
        answers.Count.ShouldBe(AgentRouteProbe.RouteCount);
        answers.All(answer => answer.Status == HttpStatusCode.Unauthorized && answer.Code == ApiErrorCode.IdentityExpired)
            .ShouldBeTrue("every agent route must refuse the old token as identity_expired");

        _ = await AgentTestHarness.TokenAsync(
            client, AgentTestHarness.SignAssertion(newKey, rotated.Id, clock.GetUtcNow()), Token);
    }

    [Fact]
    public async Task OverlapEndedAtExchange_OldKeyIsRefused_IdentityExpired_AndOverlapZeroCutsItAtOnce()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, membership) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        var oldId = await AgentTestHarness.SeedIdentityAsync(
            Fixture, org, pool, membership,
            AgentTestHarness.FixedNow.AddDays(-2),
            AgentTestHarness.FixedNow.AddDays(10),
            cancellationToken: Token);
        var created = await AgentTestHarness.CreateIdentityAsync(client, org, pool, "zero overlap", cancellationToken: Token);
        using var key = AgentTestHarness.ImportKey(created.Bundle);
        var token = await AgentTestHarness.TokenAsync(
            client, AgentTestHarness.SignAssertion(key, created.Id, clock.GetUtcNow()), Token);

        var (rotated, _) = await RotateOkAsync(client, oldId, 0, "rotate-zero-overlap", cancellationToken: Token);
        var (zero, _) = await RotateOkAsync(client, created.Id, 0, "rotate-zero-overlap-created", cancellationToken: Token);
        rotated.RotationEndsAt.ShouldBe(AgentTestHarness.FixedNow);
        zero.RotationEndsAt.ShouldBe(AgentTestHarness.FixedNow);

        using var zeroKey = AgentTestHarness.ImportKey(zero.Bundle!);
        var refused = await AgentTestHarness.ExchangeAsync(
            client, AgentTestHarness.SignAssertion(key, created.Id, clock.GetUtcNow()), cancellationToken: Token);
        var (status, code) = await CodeAsync(refused, Token);
        status.ShouldBe(HttpStatusCode.Unauthorized);
        code.ShouldBe(ApiErrorCode.IdentityExpired);

        var answers = await AgentRouteProbe.CallEveryAgentRouteAsync(client, token.Token, Token);
        answers.Count.ShouldBe(AgentRouteProbe.RouteCount);
        answers.All(answer => answer.Status == HttpStatusCode.Unauthorized && answer.Code == ApiErrorCode.IdentityExpired)
            .ShouldBeTrue("every agent route must refuse the old token as identity_expired");

        _ = await AgentTestHarness.TokenAsync(
            client, AgentTestHarness.SignAssertion(zeroKey, zero.Id, clock.GetUtcNow()), Token);
        await AssertListedAsync(client, org, created.Id, "rotated", zero.Id, zero.RotationEndsAt);
    }

    [Fact]
    public async Task TypedStateRefusals_RotateOnceRevokedAndExpired_LeaveTheRowsUnchanged()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, membership) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        var activeId = await AgentTestHarness.SeedIdentityAsync(
            Fixture, org, pool, membership,
            AgentTestHarness.FixedNow.AddDays(-2),
            AgentTestHarness.FixedNow.AddDays(10),
            cancellationToken: Token);
        var (first, _) = await RotateOkAsync(client, activeId, 60, "rotate-first", cancellationToken: Token);
        var rowsAfterFirst = await CountIdentitiesAsync(org);
        var auditsAfterFirst = await CountAuditsAsync(org, "service_identity.rotate");

        var second = await RotateRawAsync(client, activeId, 60, "rotate-second", bearer: null, Token);
        second.Status.ShouldBe(HttpStatusCode.Conflict);
        CodeOf(second.Body).ShouldBe(ApiErrorCode.IdentityRotated);
        (await CountIdentitiesAsync(org)).ShouldBe(rowsAfterFirst);
        (await CountAuditsAsync(org, "service_identity.rotate")).ShouldBe(auditsAfterFirst);

        await AgentTestHarness.ExecuteAsync(
            Fixture,
            "update public.service_identity set revoked_at = @now where id = @id",
            Token, ("now", AgentTestHarness.FixedNow), ("id", first.Id));
        var revoked = await RotateRawAsync(client, first.Id, 60, "rotate-revoked", bearer: null, Token);
        revoked.Status.ShouldBe(HttpStatusCode.Conflict);
        CodeOf(revoked.Body).ShouldBe(ApiErrorCode.IdentityRevoked);

        var expiredId = await AgentTestHarness.SeedIdentityAsync(
            Fixture, org, pool, membership,
            AgentTestHarness.FixedNow.AddDays(-10),
            AgentTestHarness.FixedNow.AddMinutes(-1),
            cancellationToken: Token);
        var expired = await RotateRawAsync(client, expiredId, 60, "rotate-expired", bearer: null, Token);
        expired.Status.ShouldBe(HttpStatusCode.Conflict);
        CodeOf(expired.Body).ShouldBe(ApiErrorCode.IdentityExpired);
        (await CountIdentitiesAsync(org)).ShouldBe(rowsAfterFirst + 1);
        (await CountAuditsAsync(org, "service_identity.rotate")).ShouldBe(auditsAfterFirst);
    }

    [Fact]
    public async Task BoundaryOverlaps_AreValidatedAtZeroAndMax_AndRefusedOutsideTheRange()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, membership) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        var identityId = await AgentTestHarness.SeedIdentityAsync(
            Fixture, org, pool, membership,
            AgentTestHarness.FixedNow.AddDays(-1),
            AgentTestHarness.FixedNow.AddDays(10),
            cancellationToken: Token);
        var before = await CountIdentitiesAsync(org);

        foreach (var overlap in new[] { -1, 4321 })
        {
            var refused = await RotateRawAsync(client, identityId, overlap, $"rotate-invalid-{overlap}", bearer: null, Token);
            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            CodeOf(refused.Body).ShouldBe(ApiErrorCode.RequestInvalid);
            refused.Body.ShouldContain("overlap_minutes");
        }

        (await CountIdentitiesAsync(org)).ShouldBe(before);
        (await CountAuditsAsync(org, "service_identity.rotate")).ShouldBe(0);

        var (rotated, _) = await RotateOkAsync(client, identityId, 4320, "rotate-max", cancellationToken: Token);
        rotated.RotationEndsAt.ShouldBe(AgentTestHarness.FixedNow.AddMinutes(4320));
    }

    [Fact]
    public async Task CrossTenantAndUnauthorizedCallers_AreRefusedWithoutRotatingTheIdentity()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, membership) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var viewer = await IdentityTestData.SeedActiveMemberAsync(Fixture, org, "viewer", cancellationToken: Token);
        var clock = AgentTestHarness.Clock();
        var identityId = await AgentTestHarness.SeedIdentityAsync(
            Fixture, org, pool, membership,
            AgentTestHarness.FixedNow.AddDays(-1),
            AgentTestHarness.FixedNow.AddDays(10),
            cancellationToken: Token);

        await using (var adminHost = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock))
        using (var adminClient = adminHost.CreateClient())
        {
            var apiToken = await CreateApiTokenAsync(adminClient, project, Token);
            var byApiToken = await RotateRawAsync(adminClient, identityId, 60, "rotate-api-token", apiToken, Token);
            byApiToken.Status.ShouldBe(HttpStatusCode.Forbidden);
            CodeOf(byApiToken.Body).ShouldBe(ApiErrorCode.PermissionDenied);

            var agent = await AgentTestHarness.CreateIdentityAsync(
                adminClient, org, pool, "self rotating agent", cancellationToken: Token);
            using var key = AgentTestHarness.ImportKey(agent.Bundle);
            var agentToken = await AgentTestHarness.TokenAsync(
                adminClient, AgentTestHarness.SignAssertion(key, agent.Id, clock.GetUtcNow()), Token);
            var byAgent = await RotateRawAsync(adminClient, agent.Id, 60, "rotate-agent-token", agentToken.Token, Token);
            byAgent.Status.ShouldBe(HttpStatusCode.Forbidden);
            CodeOf(byAgent.Body).ShouldBe(ApiErrorCode.PermissionDenied);
        }

        await using (var viewerHost = AgentTestHarness.Host(Fixture, Keys, org, project, viewer, clock))
        using (var viewerClient = viewerHost.CreateClient())
        {
            var byViewer = await RotateRawAsync(viewerClient, identityId, 60, "rotate-viewer", bearer: null, Token);
            byViewer.Status.ShouldBe(HttpStatusCode.Forbidden);
            CodeOf(byViewer.Body).ShouldBe(ApiErrorCode.Forbidden);
        }

        var (foreignOrg, foreignProject) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (foreignAdmin, _) = await AgentTestHarness.SeedAdminAsync(Fixture, foreignOrg, Token);
        await using (var foreignHost = AgentTestHarness.Host(Fixture, Keys, foreignOrg, foreignProject, foreignAdmin, clock))
        using (var foreignClient = foreignHost.CreateClient())
        {
            var cross = await RotateRawAsync(foreignClient, identityId, 60, "rotate-cross-tenant", bearer: null, Token);
            cross.Status.ShouldBe(HttpStatusCode.NotFound);
            CodeOf(cross.Body).ShouldBe(ApiErrorCode.NotFound);

            var random = await RotateRawAsync(foreignClient, Guid.CreateVersion7(), 60, "rotate-random", bearer: null, Token);
            random.Status.ShouldBe(HttpStatusCode.NotFound);
            CodeOf(random.Body).ShouldBe(ApiErrorCode.NotFound);
        }

        (await CountIdentitiesAsync(org)).ShouldBe(2, "the seeded identity and the agent's own; no successor row");
        (await CountAuditsAsync(org, "service_identity.rotate")).ShouldBe(0);
    }

    [Fact]
    public async Task ConcurrentRotations_ExactlyOneSucceeds_AndTheOtherIsRefusedAsAlreadyRotated()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, membership) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        var identityId = await AgentTestHarness.SeedIdentityAsync(
            Fixture, org, pool, membership,
            AgentTestHarness.FixedNow.AddDays(-1),
            AgentTestHarness.FixedNow.AddDays(10),
            cancellationToken: Token);
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        var pair = await Task.WhenAll(
            RotateRawAsync(client, identityId, 60, "rotate-race-one", bearer: null, Token),
            RotateRawAsync(client, identityId, 60, "rotate-race-two", bearer: null, Token));

        pair.Count(answer => answer.Status == HttpStatusCode.OK).ShouldBe(1);
        pair.Count(answer => answer.Status == HttpStatusCode.Conflict).ShouldBe(1);
        pair.Single(answer => answer.Status == HttpStatusCode.Conflict).Body
            .ShouldContain(ApiErrorCode.IdentityRotated);
        (await CountIdentitiesAsync(org)).ShouldBe(2);
        (await CountAuditsAsync(org, "service_identity.rotate")).ShouldBe(1);
    }

    [Fact]
    public async Task RevokeWinningDuringRotation_ReturnsIdentityRevoked_AndRollsBackTheSuccessor()
    {
        var (org, project) = await Fixture.SeedProjectAsync(cancellationToken: Token);
        var (admin, membership) = await AgentTestHarness.SeedAdminAsync(Fixture, org, Token);
        var pool = await AgentTestHarness.SeedPoolAsync(Fixture, org, Token);
        var clock = AgentTestHarness.Clock();
        var identityId = await AgentTestHarness.SeedIdentityAsync(
            Fixture, org, pool, membership,
            AgentTestHarness.FixedNow.AddDays(-2),
            AgentTestHarness.FixedNow.AddDays(10),
            cancellationToken: Token);
        await using var host = AgentTestHarness.Host(Fixture, Keys, org, project, admin, clock);
        using var client = host.CreateClient();

        await using var blocker = new NpgsqlConnection(Fixture.OwnerConnectionString);
        await blocker.OpenAsync(Token);
        await ExecAsync(blocker, "begin", Token);
        await using (var lockRow = blocker.CreateCommand())
        {
            lockRow.CommandText = "select id from public.service_identity where id = @id for update";
            lockRow.Parameters.AddWithValue("id", identityId);
            await lockRow.ExecuteScalarAsync(Token);
        }

        var rotation = RotateRawAsync(client, identityId, 60, "rotate-vs-revoke", bearer: null, Token);
        var waiting = await WaitForRotationToWaitAsync(Token);
        waiting.ShouldBeTrue("the rotation should wait on the locked identity row");

        await using (var revoke = blocker.CreateCommand())
        {
            revoke.CommandText = "update public.service_identity set revoked_at = now() where id = @id";
            revoke.Parameters.AddWithValue("id", identityId);
            await revoke.ExecuteNonQueryAsync(Token);
        }

        await ExecAsync(blocker, "commit", Token);
        var refused = await rotation;
        refused.Status.ShouldBe(HttpStatusCode.Conflict);
        CodeOf(refused.Body).ShouldBe(ApiErrorCode.IdentityRevoked);

        (await CountIdentitiesAsync(org)).ShouldBe(1);
        (await AgentTestHarness.ScalarAsync<long>(
            Fixture,
            "select count(*) from public.service_identity where org_id = @org and rotated_to_id is null",
            Token, ("org", org))).ShouldBe(1);
        (await CountAuditsAsync(org, "service_identity.rotate")).ShouldBe(0);
    }

    private static async Task ExecAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<bool> WaitForRotationToWaitAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var waiting = await AgentTestHarness.ScalarAsync<long>(
                Fixture,
                """
                select count(*) from pg_stat_activity
                 where datname = current_database()
                   and state = 'active'
                   and wait_event_type = 'Lock'
                   and query ilike '%rotation_ends_at%'
                """,
                cancellationToken);
            if (waiting > 0)
            {
                return true;
            }

            await Task.Delay(25, cancellationToken);
        }

        return false;
    }

    private Task<long> CountIdentitiesAsync(Guid org) => AgentTestHarness.ScalarAsync<long>(
        Fixture, "select count(*) from public.service_identity where org_id = @org", Token, ("org", org));

    private Task<long> CountAuditsAsync(Guid org, string action) => AgentTestHarness.ScalarAsync<long>(
        Fixture,
        "select count(*) from public.audit_log where org_id = @org and action = @action",
        Token, ("org", org), ("action", action));

    private static async Task AssertListedAsync(
        HttpClient client,
        Guid org,
        Guid identityId,
        string status,
        Guid? rotatedToId,
        DateTimeOffset? rotationEndsAt)
    {
        using var list = await AgentTestHarness.SendAsync(
            client, HttpMethod.Get, $"/v1/orgs/{org:D}/service-identities?limit=50", cancellationToken: Token);
        var body = await list.Content.ReadAsStringAsync(Token);
        list.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        var page = JsonSerializer.Deserialize<ServiceIdentityListResponse>(body, AgentTestHarness.Json)!;
        var item = page.Items.Single(view => view.Id == identityId);
        item.Status.ShouldBe(status);
        item.RotatedToId.ShouldBe(rotatedToId);
        item.RotationEndsAt.ShouldBe(rotationEndsAt);
    }

    private static async Task<string> CreateApiTokenAsync(
        HttpClient client,
        Guid project,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/projects/{project:D}/api-tokens");
        request.Headers.Add("Idempotency-Key", "create-token-for-rotate-" + Guid.CreateVersion7().ToString("N"));
        request.Content = new StringContent(
            JsonSerializer.Serialize(
                new
                {
                    name = "rotate probe",
                    permissions = ProbePermissions,
                    expires_at = AgentTestHarness.FixedNow.AddDays(7),
                },
                AgentTestHarness.Json),
            Encoding.UTF8,
            "application/json");
        using var response = await client.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("token").GetString()!;
    }
}
