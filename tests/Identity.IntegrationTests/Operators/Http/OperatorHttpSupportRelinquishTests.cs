using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Identity.Sessions.Http;
using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.OperatorHttpSupportHelpers;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// An operator gives back their own support grant: a pending request is withdrawn, an approved grant ends at
/// once, a repeat writes nothing, and another operator's grant and an unknown id give the same 404.
/// </summary>
[Trait("Category", "Docker")]
public sealed class OperatorHttpSupportRelinquishTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<(HttpStatusCode Status, string Body, Guid? Id, string? State)> RelinquishAsync(
        HttpClient client, SignedInOperator signed, Guid grantId)
    {
        using var response = await SendOperatorAsync(
            client, HttpMethod.Post, $"/internal/operator/support-grants/{grantId:D}/relinquish", signed);
        var body = await response.Content.ReadAsStringAsync(Token);
        using var document = body.Length == 0 ? null : JsonDocument.Parse(body);
        Guid? id = document?.RootElement.TryGetProperty("id", out var idValue) == true ? idValue.GetGuid() : null;
        var state = document?.RootElement.TryGetProperty("state", out var stateValue) == true
            ? stateValue.GetString()
            : null;
        return (response.StatusCode, body, id, state);
    }

    private async Task<long> CountAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    private Task<long> RevokeAuditAsync(Guid org, Guid grant) =>
        CountAsync(
            """
            select count(*) from public.audit_log
             where org_id = @org and action = 'support_grant.revoke' and object_type = 'support_grant'
               and object_id = @object and actor_type = 'platform_operator'
            """,
            ("org", org), ("object", grant.ToString("D")));

    private Task<long> RevokedEventAsync(Guid org, Guid grant) =>
        CountAsync(
            """
            select count(*) from public.security_event
             where org_id = @org and type = 'support_access'
               and details->>'action' = 'revoked' and details->>'grant_id' = @grant
            """,
            ("org", org), ("grant", grant.ToString("D")));

    private Task<long> OutboxForGrantAsync(Guid org, Guid grant) =>
        CountAsync(
            "select count(*) from public.outbox where org_id = @org and aggregate_id = @grant and aggregate_type = 'support_grant'",
            ("org", org), ("grant", grant));

    private Task<long> OutboxForOrgAsync(Guid org) =>
        CountAsync("select count(*) from public.outbox where org_id = @org", ("org", org));

    private Task<bool> IsRevokedAsync(Guid grant) =>
        CountAsync(
            "select count(*) from public.support_grant where id = @grant and revoked_at is not null",
            ("grant", grant)).ContinueWith(task => task.Result == 1L, TaskScheduler.Default);

    [Fact]
    public async Task OwnPendingRequest_Relinquish_WithdrawsItAndAuditsTheOperator()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "relinq-pending");
        var project = await SeedProjectAsync(host, org, "relinq-pending-project");
        var subject = "op-relinq-pending-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        var grant = await SeedGrantAsync(host, org, operatorId, [project], "requested");

        var answer = await RelinquishAsync(client, signed, grant);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.Id.ShouldBe(grant);
        answer.State.ShouldBe("revoked");
        (await IsRevokedAsync(grant)).ShouldBeTrue();
        (await RevokeAuditAsync(org, grant)).ShouldBe(1L);
        (await CountAsync(
            "select count(*) from public.audit_log where org_id = @org and object_id = @object and actor_id = @actor",
            ("org", org), ("object", grant.ToString("D")), ("actor", operatorId.ToString("D")))).ShouldBe(1L);
        (await RevokedEventAsync(org, grant)).ShouldBe(1L);
        (await OutboxForGrantAsync(org, grant)).ShouldBe(0L);
    }

    [Fact]
    public async Task OwnApprovedGrant_Relinquish_EndsItAndNextReadIsRefusedAtOnce()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "relinq-approved");
        var project = await SeedProjectAsync(host, org, "relinq-approved-project");
        var subject = "op-relinq-approved-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        var grant = await SeedGrantAsync(host, org, operatorId, [project], "approved");

        using (var before = await GetProjectsAsync(client, signed, org))
        {
            before.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var answer = await RelinquishAsync(client, signed, grant);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.State.ShouldBe("revoked");
        (await IsRevokedAsync(grant)).ShouldBeTrue();
        (await RevokeAuditAsync(org, grant)).ShouldBe(1L);
        (await OutboxForGrantAsync(org, grant)).ShouldBe(0L);
        using (var after = await GetProjectsAsync(client, signed, org))
        {
            after.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await ErrorCodeAsync(after)).ShouldBe("support_grant_expired");
        }
    }

    [Fact]
    public async Task RelinquishWhileAPlanAssignmentHoldsTheAuditLock_DoesNotDeadlock()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "relinq-lock");
        var project = await SeedProjectAsync(host, org, "relinq-lock-project");
        var subject = "op-relinq-lock-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        var grant = await SeedGrantAsync(host, org, operatorId, [project], "approved");

        // A plan assignment under the same billing:write grant holds the org audit chain lock, then takes
        // FOR KEY SHARE on the grant through its FK insert.
        await using var holder = new NpgsqlConnection(fixture.OwnerConnectionString);
        await holder.OpenAsync(Token);
        await using var holding = await holder.BeginTransactionAsync(Token);
        await using (var lockCommand = holder.CreateCommand())
        {
            lockCommand.Transaction = holding;
            lockCommand.CommandText = "select pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtext('audit:' || @org))";
            lockCommand.Parameters.AddWithValue("org", org.ToString("D"));
            await lockCommand.ExecuteNonQueryAsync(Token);
        }

        var pending = RelinquishAsync(client, signed, grant);

        // Wait until the give-back holds its row lock and is blocked on the org audit chain lock.
        var blocked = false;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!blocked && DateTime.UtcNow < deadline)
        {
            await using var probe = holder.CreateCommand();
            probe.Transaction = holding;
            probe.CommandText =
                """
                select count(*) from pg_catalog.pg_locks l
                 where l.locktype = 'advisory' and not l.granted and l.objsubid = 1
                   and l.classid::int8 = ((pg_catalog.hashtext('audit:' || @org)::int8 >> 32) & 4294967295)
                   and l.objid::int8 = (pg_catalog.hashtext('audit:' || @org)::int8 & 4294967295)
                """;
            probe.Parameters.AddWithValue("org", org.ToString("D"));
            blocked = (long)(await probe.ExecuteScalarAsync(Token))! > 0;
            if (!blocked)
            {
                await Task.Delay(20, Token);
            }
        }

        blocked.ShouldBeTrue("the give-back must be waiting on the audit chain lock");
        await using (var timeoutCommand = holder.CreateCommand())
        {
            timeoutCommand.Transaction = holding;
            timeoutCommand.CommandText = "set local lock_timeout = '2s'";
            await timeoutCommand.ExecuteNonQueryAsync(Token);
        }

        await using (var keyShare = holder.CreateCommand())
        {
            keyShare.Transaction = holding;
            keyShare.CommandText = "select 1 from public.support_grant where id = @grant for key share";
            keyShare.Parameters.AddWithValue("grant", grant);
            await keyShare.ExecuteNonQueryAsync(Token);
        }

        await holding.CommitAsync(Token);
        var answer = await pending;
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.State.ShouldBe("revoked");
        (await RevokeAuditAsync(org, grant)).ShouldBe(1L);
    }

    [Fact]
    public async Task RepeatedRelinquish_AnswersTheEndedStateAndWritesOneAuditRow()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "relinq-repeat");
        var project = await SeedProjectAsync(host, org, "relinq-repeat-project");
        var subject = "op-relinq-repeat-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        var grant = await SeedGrantAsync(host, org, operatorId, [project], "approved");

        var first = await RelinquishAsync(client, signed, grant);
        var second = await RelinquishAsync(client, signed, grant);

        first.Status.ShouldBe(HttpStatusCode.OK, first.Body);
        second.Status.ShouldBe(HttpStatusCode.OK, second.Body);
        second.Id.ShouldBe(grant);
        second.State.ShouldBe("revoked");
        (await RevokeAuditAsync(org, grant)).ShouldBe(1L);
        (await RevokedEventAsync(org, grant)).ShouldBe(1L);
        (await OutboxForOrgAsync(org)).ShouldBe(0L);
    }

    [Fact]
    public async Task TwoParallelRelinquishes_OneTransitionAndOneAuditRow()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "relinq-race");
        var project = await SeedProjectAsync(host, org, "relinq-race-project");
        var subject = "op-relinq-race-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        var grant = await SeedGrantAsync(host, org, operatorId, [project], "approved");

        var answers = await Task.WhenAll(
            RelinquishAsync(client, signed, grant),
            RelinquishAsync(client, signed, grant));

        foreach (var answer in answers)
        {
            answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
            answer.Id.ShouldBe(grant);
            answer.State.ShouldBe("revoked");
        }

        (await IsRevokedAsync(grant)).ShouldBeTrue();
        (await RevokeAuditAsync(org, grant)).ShouldBe(1L);
        (await RevokedEventAsync(org, grant)).ShouldBe(1L);
    }

    [Fact]
    public async Task ExpiredGrant_Relinquish_AnswersExpiredAndWritesNothing()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "relinq-expired");
        var project = await SeedProjectAsync(host, org, "relinq-expired-project");
        var subject = "op-relinq-expired-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        var grant = await SeedGrantAsync(host, org, operatorId, [project], "expired");

        var answer = await RelinquishAsync(client, signed, grant);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.Id.ShouldBe(grant);
        answer.State.ShouldBe("expired");
        (await IsRevokedAsync(grant)).ShouldBeFalse("an expired grant is not revoked");
        (await RevokeAuditAsync(org, grant)).ShouldBe(0L);
        (await RevokedEventAsync(org, grant)).ShouldBe(0L);
        (await OutboxForOrgAsync(org)).ShouldBe(0L);
    }

    [Fact]
    public async Task AnotherOperatorsGrant_AndAnUnknownId_GiveTheSameRefusal()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "relinq-foreign");
        var project = await SeedProjectAsync(host, org, "relinq-foreign-project");
        var otherSubject = "op-relinq-owner-" + Guid.CreateVersion7().ToString("N");
        var (ownerClient, ownerSigned) = await SignInOperatorAsync(host, otherSubject);
        var ownerId = await host.OperatorIdAsync(otherSubject);
        var grant = await SeedGrantAsync(host, org, ownerId, [project], "approved");
        var strangerSubject = "op-relinq-stranger-" + Guid.CreateVersion7().ToString("N");
        var (strangerClient, strangerSigned) = await SignInOperatorAsync(host, strangerSubject);

        // Positive control: the owner ends their own grant.
        var own = await RelinquishAsync(ownerClient, ownerSigned, grant);
        own.Status.ShouldBe(HttpStatusCode.OK, own.Body);

        var foreign = await RelinquishAsync(strangerClient, strangerSigned, grant);
        var unknown = await RelinquishAsync(strangerClient, strangerSigned, Guid.CreateVersion7());

        foreign.Status.ShouldBe(HttpStatusCode.NotFound, foreign.Body);
        unknown.Status.ShouldBe(HttpStatusCode.NotFound, unknown.Body);
        WithoutRequestIds(foreign.Body).ShouldBe(WithoutRequestIds(unknown.Body));
        (await RevokeAuditAsync(org, grant)).ShouldBe(1L);

        // The requester is the session's operator row, not its name: the same subject under another issuer,
        // with a grant in another organization, is somebody else.
        var otherOrg = await SeedOrgAsync(host, "relinq-namesake");
        var otherProject = await SeedProjectAsync(host, otherOrg, "relinq-namesake-project");
        var namesake = await SeedNamesakeAsync(strangerSubject);
        var namesakeGrant = await SeedGrantAsync(host, otherOrg, namesake, [otherProject], "approved");

        var borrowed = await RelinquishAsync(strangerClient, strangerSigned, namesakeGrant);

        borrowed.Status.ShouldBe(HttpStatusCode.NotFound, borrowed.Body);
        (await IsRevokedAsync(namesakeGrant)).ShouldBeFalse();
    }

    private async Task<Guid> SeedNamesakeAsync(string subject)
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            insert into public.platform_operator (issuer, subject)
            values ('https://namesake.example.invalid', @subject)
            returning id
            """;
        command.Parameters.AddWithValue("subject", subject);
        return (Guid)(await command.ExecuteScalarAsync(Token))!;
    }

    [Fact]
    public async Task EndedSession_Relinquish_Is401()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "relinq-session");
        var project = await SeedProjectAsync(host, org, "relinq-session-project");
        var subject = "op-relinq-session-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        var grant = await SeedGrantAsync(host, org, operatorId, [project], "approved");

        using (var signOut = await SendOperatorAsync(
            client, HttpMethod.Post, "/internal/operator/session/sign-out", signed))
        {
            signOut.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var answer = await RelinquishAsync(client, signed, grant);

        answer.Status.ShouldBe(HttpStatusCode.Unauthorized, answer.Body);
        (await IsRevokedAsync(grant)).ShouldBeFalse();
        (await RevokeAuditAsync(org, grant)).ShouldBe(0L);
    }

    [Fact]
    public async Task OldSignIn_Relinquish_StillWorks()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "relinq-age");
        var project = await SeedProjectAsync(host, org, "relinq-age-project");
        var subject = "op-relinq-age-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        var grant = await SeedGrantAsync(host, org, operatorId, [project], "approved");
        await OperatorSignInAge.AgeAsync(host, subject, TimeSpan.FromMinutes(16));

        var answer = await RelinquishAsync(client, signed, grant);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.State.ShouldBe("revoked");
    }

    [Fact]
    public async Task TenantAdminCredential_AndCiToken_AreRefused()
    {
        var now = DateTimeOffset.UtcNow;
        using var host = new OperatorHttpTestHost(
            fixture, tenantSurface: true, clockStart: now,
            assuranceCheckedOn: DateOnly.FromDateTime(now.UtcDateTime).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        var org = await SeedOrgAsync(host, "relinq-creds");
        var project = await SeedProjectAsync(host, org, "relinq-creds-project");
        using var tenantClient = host.CreateTenantClient();
        var admin = await host.SignInMemberAsync(tenantClient, org, project, "tenant_admin");
        var subject = "op-relinq-creds-" + Guid.CreateVersion7().ToString("N");
        var (opClient, _) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        var grant = await SeedGrantAsync(host, org, operatorId, [project], "approved");
        var credentials = await OperatorHttpTenantCredentials.MintAsync(tenantClient, admin, now.AddDays(180));

        using (var tenantRequest = new HttpRequestMessage(
            HttpMethod.Post, $"/internal/operator/support-grants/{grant:D}/relinquish"))
        {
            tenantRequest.Headers.Add("Cookie", SessionCookieNames.Session + "=" + admin.SessionCookie);
            tenantRequest.Headers.Add("X-Evidgate-Org", org.ToString("D"));
            using var refused = await opClient.SendAsync(tenantRequest, Token);
            refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await ErrorCodeAsync(refused)).ShouldBe("unauthenticated");
        }

        using (var ciRequest = new HttpRequestMessage(
            HttpMethod.Post, $"/internal/operator/support-grants/{grant:D}/relinquish"))
        {
            ciRequest.Headers.Add("Authorization", "Bearer " + credentials.CiToken);
            using var refused = await opClient.SendAsync(ciRequest, Token);
            refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await ErrorCodeAsync(refused)).ShouldBe("unauthenticated");
        }

        (await IsRevokedAsync(grant)).ShouldBeFalse();
        (await RevokeAuditAsync(org, grant)).ShouldBe(0L);
    }

    [Fact]
    public async Task RelinquishedUsageGrant_NextReadIsRefused_AndTheReadAuditNamesItsPeriod()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "relinq-usage");
        var grant = await world.GrantAsync("approved", "usage:read");

        var read = await world.ReadUsageAsync();
        read.Status.ShouldBe(HttpStatusCode.OK, read.Body);
        (await world.UsageReadAuditAsync(grant)).ShouldBe(1L);

        var period = await OperatorUsageWorld.OwnerScalarAsync<string>(
            """
            select metadata->>'period' from public.audit_log
             where org_id = @org and action = 'support.read' and object_type = 'usage_summary'
               and metadata->>'support_grant_id' = @grant
             order by seq desc limit 1
            """,
            world.Host, ("org", world.Org), ("grant", grant.ToString("D")));
        period.ShouldBe(world.Period);

        var answer = await RelinquishAsync(world.Client, world.Signed, grant);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.State.ShouldBe("revoked");

        var after = await world.ReadUsageAsync();
        after.Status.ShouldBe(HttpStatusCode.Forbidden, after.Body);
        after.ErrorCode.ShouldBe("support_grant_expired");
    }

    private static string WithoutRequestIds(string body)
    {
        var node = JsonNode.Parse(body)!;
        var error = node["error"]!.AsObject();
        error.Remove("request_id");
        error.Remove("trace_id");
        return node.ToJsonString();
    }
}
