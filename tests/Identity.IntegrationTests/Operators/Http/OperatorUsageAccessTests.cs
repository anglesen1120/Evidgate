using System.Net;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.OperatorHttpSupportHelpers;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The grant boundary of the operator usage route: a refusal never runs the usage query, never leaks a number and
/// never writes a support.read row; revoke and expiry end access on the next request; a failed audit write returns
/// no data; and a reused pooled operator connection carries no grant or row into the next request.
/// </summary>
[Trait("Category", "Docker")]
public sealed class OperatorUsageAccessTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("none", "no_support_grant")]
    [InlineData("requested", "no_support_grant")]
    [InlineData("expired", "support_grant_expired")]
    [InlineData("revoked", "support_grant_expired")]
    [InlineData("project_scope", "no_support_grant")]
    [InlineData("billing_scope", "no_support_grant")]
    [InlineData("other_operator", "no_support_grant")]
    [InlineData("unknown_org", "no_support_grant")]
    public async Task RefusedUsageRead_ForbidsWithoutRunningTheQueryOrWritingAnAuditRow(
        string scenario, string expectedCode)
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "usage-refuse-" + scenario);
        await world.SeedCounterAsync(null, "results", 42m, 100m);
        var targetOrg = world.Org;
        HttpClient? otherClient = null;
        SignedInOperator? otherSigned = null;

        switch (scenario)
        {
            case "requested":
            case "expired":
            case "revoked":
                await world.GrantAsync(state: scenario);
                break;
            case "project_scope":
                await world.GrantAsync(scope: "project:read");
                break;
            case "billing_scope":
                await world.GrantAsync(scope: "billing:write");
                break;
            case "other_operator":
                var other = await world.AddOperatorAsync();
                otherClient = other.Client;
                otherSigned = other.Signed;
                await world.GrantAsync(holder: other.Id);
                break;
            case "unknown_org":
                targetOrg = Guid.CreateVersion7();
                break;
            default:
                break;
        }

        var opensBefore = world.Host.TenantScopes.Opens;
        var answer = await world.ReadUsageAsync(targetOrg);

        answer.Status.ShouldBe(HttpStatusCode.Forbidden);
        answer.ErrorCode.ShouldBe(expectedCode);
        answer.AccessHeader.ShouldBeNull();
        answer.Body.ShouldNotContain("results");
        answer.Body.ShouldNotContain("\"metrics\"");
        world.Host.TenantScopes.Opens.ShouldBe(opensBefore, "a refused usage read runs no usage query");
        (await OperatorUsageWorld.OwnerScalarAsync<long>(
            "select count(*) from public.audit_log where org_id = @org and action = 'support.read'",
            world.Host, ("org", targetOrg))).ShouldBe(0L, "a refused read writes no support.read audit row");

        if (otherClient is not null)
        {
            // The grant works for the operator it names, so the refusal came from grant ownership.
            var allowed = await world.ReadUsageAsync(world.Org, otherClient, otherSigned);
            allowed.Status.ShouldBe(HttpStatusCode.OK, allowed.Body);
            world.Host.TenantScopes.Opens.ShouldBeGreaterThan(opensBefore);
        }
    }

    [Fact]
    public async Task UnknownOrgAndNoGrant_ReturnIdenticalRefusalBodies()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "usage-identical");

        var unknown = await world.ReadUsageAsync(Guid.CreateVersion7());
        var noGrant = await world.ReadUsageAsync(world.Org);

        unknown.Status.ShouldBe(HttpStatusCode.Forbidden);
        noGrant.Status.ShouldBe(HttpStatusCode.Forbidden);
        unknown.ErrorCode.ShouldBe("no_support_grant");
        noGrant.ErrorCode.ShouldBe("no_support_grant");
        unknown.AccessHeader.ShouldBeNull();
        noGrant.AccessHeader.ShouldBeNull();
        unknown.WithoutRequestIds().ShouldBe(noGrant.WithoutRequestIds());
    }

    [Fact]
    public async Task RevokeAndExpiryAtNow_EndAccessOnTheNextRequestWithoutNewAuditRow()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "usage-revoke");
        await world.SeedCounterAsync(null, "results", 33m, 100m);
        var grant = await world.FileAndApproveAsync(["usage:read"], null);

        var first = await world.ReadUsageAsync();
        first.Status.ShouldBe(HttpStatusCode.OK, first.Body);
        (await world.UsageReadAuditAsync(grant)).ShouldBe(1L);

        using (var revoked = await RevokeAsync(world.Tenant, world.Admin, grant))
        {
            revoked.StatusCode.ShouldBe(HttpStatusCode.OK, await revoked.Content.ReadAsStringAsync(Token));
        }

        var afterRevoke = await world.ReadUsageAsync();
        afterRevoke.Status.ShouldBe(HttpStatusCode.Forbidden);
        afterRevoke.ErrorCode.ShouldBe("support_grant_expired");
        (await world.UsageReadAuditAsync(grant)).ShouldBe(1L);

        var expiring = await world.GrantAsync();
        var beforeExpiry = await world.ReadUsageAsync();
        beforeExpiry.Status.ShouldBe(HttpStatusCode.OK, beforeExpiry.Body);
        (await world.UsageReadAuditAsync(expiring)).ShouldBe(1L);

        await world.Host.ExecuteSuperuserSqlAsync(
            "set session_replication_role = replica; update public.support_grant set expires_at = now() where id = @g",
            ("g", expiring));
        var afterExpiry = await world.ReadUsageAsync();
        afterExpiry.Status.ShouldBe(HttpStatusCode.Forbidden);
        afterExpiry.ErrorCode.ShouldBe("support_grant_expired");
        afterExpiry.Body.ShouldNotContain("\"metrics\"");
        (await world.UsageReadAuditAsync(expiring)).ShouldBe(1L);
    }

    [Fact]
    public async Task AuditWriteFailure_ReturnsNoDataAndNoAuditRow()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var world = await OperatorUsageWorld.CreateAsync(dedicated, "usage-auditfail");
        await world.GrantAsync();
        await world.SeedCounterAsync(null, "results", 777m, 1000m);
        var before = await world.ReadUsageAsync();
        before.Status.ShouldBe(HttpStatusCode.OK, before.Body);
        Results(before).ShouldBe(777m);
        await world.Host.ExecuteOwnerSqlAsync(
            """
            create or replace function public.reject_usage_read_audit() returns trigger
            language plpgsql as $$ begin raise exception 'forced audit write failure'; end $$;
            create trigger reject_usage_read_audit before insert on public.audit_log
              for each row execute function public.reject_usage_read_audit();
            """);

        var refused = await world.ReadUsageAsync();

        refused.Status.ShouldBe(HttpStatusCode.InternalServerError, refused.Body);
        refused.ErrorCode.ShouldBe("internal_error");
        // Request and trace ids are random hex and could hold the digits by chance.
        refused.WithoutRequestIds().ShouldNotContain("777");
        refused.Body.ShouldNotContain("\"metrics\"");
        (await CountSupportReadsAsync(world)).ShouldBe(1L, "only the read before the failure is recorded");

        await world.Host.ExecuteOwnerSqlAsync("drop trigger reject_usage_read_audit on public.audit_log");
        var after = await world.ReadUsageAsync();
        after.Status.ShouldBe(HttpStatusCode.OK, after.Body);
        (await CountSupportReadsAsync(world)).ShouldBe(2L);
    }

    private static Task<long> CountSupportReadsAsync(OperatorUsageWorld world) =>
        OperatorUsageWorld.OwnerScalarAsync<long>(
            "select count(*) from public.audit_log where org_id = @org and action = 'support.read'",
            world.Host, ("org", world.Org));

    [Fact]
    public async Task PooledOperatorConnection_ReusesWithoutLeakingGrantOrRows()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "usage-pool", ";Maximum Pool Size=1");
        await world.GrantAsync();
        var (orgB, _) = await world.AddOrgAsync("usage-pool-b");
        await world.GrantAsync(org: orgB);
        await world.SeedCounterAsync(null, "results", 41m, 100m);
        await world.SeedCounterAsync(null, "results", 97m, 100m, org: orgB);
        var source = world.Host.Services.GetRequiredService<OperatorDataSource>().Value!;

        var readA = await world.ReadUsageAsync();
        readA.Status.ShouldBe(HttpStatusCode.OK, readA.Body);
        Results(readA).ShouldBe(41m);
        int pidAfterA;
        await using (var connection = await source.OpenConnectionAsync(Token))
        {
            pidAfterA = await BackendPidAsync(connection);
            await AssertNoGrantContextAsync(connection, orgB);
        }

        var readB = await world.ReadUsageAsync(orgB);
        readB.Status.ShouldBe(HttpStatusCode.OK, readB.Body);
        Results(readB).ShouldBe(97m);
        await using (var connection = await source.OpenConnectionAsync(Token))
        {
            (await BackendPidAsync(connection)).ShouldBe(pidAfterA, "the pool reuses its one connection");
            await AssertNoGrantContextAsync(connection, world.Org);
        }

        // The same pool still serves a fresh request with its own grant context.
        var again = await world.ReadUsageAsync();
        again.Status.ShouldBe(HttpStatusCode.OK, again.Body);
        Results(again).ShouldBe(41m);
    }

    private static decimal? Results(UsageAnswer answer) =>
        UsageJson.Number(
            answer.Json.GetProperty("metrics").EnumerateArray()
                .Single(metric => metric.GetProperty("metric").GetString() == "results"),
            "used");

    private static async Task AssertNoGrantContextAsync(NpgsqlConnection connection, Guid otherOrg)
    {
        (await ScalarAsync(connection, "select current_user")).ShouldBe("evidgate_operator");
        (await ScalarAsync(connection, "select coalesce(current_setting('evidgate.support_grant_id', true), '')"))
            .ShouldBe(string.Empty);
        (await ScalarAsync(connection, "select coalesce(current_setting('evidgate.operator_user_id', true), '')"))
            .ShouldBe(string.Empty);
        (await ScalarAsync(connection, "select coalesce(current_setting('evidgate.org_id', true), '')"))
            .ShouldBe(string.Empty);
        (await ScalarAsync(connection, "select coalesce(current_setting('evidgate.project_id', true), '')"))
            .ShouldBe(string.Empty);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                select count(*)::bigint from public.quota_counter
                 where org_id = @other
                """;
            command.Parameters.AddWithValue("other", otherOrg);
            ((long)(await command.ExecuteScalarAsync(Token))!).ShouldBe(0L);
        }

        (await CountCountersAsync(connection)).ShouldBe(0L);
    }

    private static async Task<long> CountCountersAsync(NpgsqlConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "select count(*)::bigint from public.quota_counter";
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    private static async Task<int> BackendPidAsync(NpgsqlConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "select pg_backend_pid()";
        return (int)(await command.ExecuteScalarAsync(Token))!;
    }

    private static async Task<string> ScalarAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (string)(await command.ExecuteScalarAsync(Token))!;
    }
}
