using System.Net;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Identity.Sessions.Http;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.OperatorHttpSupportHelpers;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// Boundaries of the grant-scoped usage read: two live grants where only one names usage:read,
/// usage:read beside project:read, a suspended organization, the expiry boundary, and the operator ingress
/// refusing tenant credentials for the usage route.
/// </summary>
[Trait("Category", "Docker")]
public sealed class OperatorUsageBoundaryTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TwoLiveGrants_OnlyTheUsageReadOneOpensUsage_AndIsTheAuditedGrant()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "boundary-two-grants");
        await world.SeedCounterAsync(null, "results", 17m, 50m);
        // The project grant lasts longer, so operator_grant_lookup answers it first; the usage route must
        // still continue to the second live grant instead of refusing on the first.
        var projectGrant = await world.GrantAsync(
            scope: "project:read", expiresAt: DateTimeOffset.UtcNow.AddHours(3));
        var usageGrant = await world.GrantAsync(
            scope: "usage:read", expiresAt: DateTimeOffset.UtcNow.AddHours(1));

        var answer = await world.ReadUsageAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.AccessHeader.ShouldBe(usageGrant.ToString("D"), "the access header names the grant that admitted the read");
        var results = UsageJson.Metrics(answer.Json)["results"];
        UsageJson.Number(results, "used").ShouldBe(17m);
        UsageJson.Number(results, "limit").ShouldBe(50m);
        UsageJson.Text(results, "limit_source").ShouldBe("own");
        (await world.UsageReadAuditAsync(usageGrant)).ShouldBe(1L);
        (await world.UsageReadAuditAsync(projectGrant)).ShouldBe(0L);
    }

    [Fact]
    public async Task UsageReadMixedWithProjectRead_ReturnsOrgWideTotalsOnly_AndKeepsTheNamedProject()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "boundary-mixed-scopes");
        await world.SeedCounterAsync(null, "results", 40m, 100m);
        await world.SeedCounterAsync(world.First, "results", 12m, 60m);
        await world.SeedCounterAsync(world.Second, "results", 28m, 80m);
        await world.SeedRollupAsync(world.First, "results", 12m);
        await world.SeedRollupAsync(world.Second, "results", 28m);
        var grant = await world.FileAndApproveAsync(["usage:read", "project:read"], [world.First]);

        var answer = await world.ReadUsageAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.AccessHeader.ShouldBe(grant.ToString("D"));
        UsageJson.Number(UsageJson.Metrics(answer.Json)["results"], "used").ShouldBe(40m);
        WorldHasNoProjectRows(answer, world);
        (await world.UsageReadAuditAsync(grant)).ShouldBe(1L);

        // The same grant's project:read half still opens only the project it lists, nowhere else.
        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"/internal/operator/orgs/{world.Org:D}/projects");
        request.Headers.Add("Cookie", world.Signed.CookieHeader);
        using var projects = await world.Client.SendAsync(request, Token);
        var body = await projects.Content.ReadAsStringAsync(Token);
        projects.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        body.ShouldContain(world.First.ToString("D"));
        body.ShouldNotContain(world.Second.ToString("D"));
    }

    [Fact]
    public async Task UsageRead_ForASuspendedOrganization_StillReturnsItsOwnTotals()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "boundary-suspended-org");
        await world.SeedCounterAsync(null, "results", 23m, 80m);
        var grant = await world.GrantAsync();
        await world.Host.ExecuteOwnerSqlAsync(
            "update public.organization set status = 'suspended' where id = @org", ("org", world.Org));

        var answer = await world.ReadUsageAsync();

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        answer.AccessHeader.ShouldBe(grant.ToString("D"));
        UsageJson.Number(UsageJson.Metrics(answer.Json)["results"], "used").ShouldBe(23m);
        (await world.UsageReadAuditAsync(grant)).ShouldBe(1L);
    }

    [Fact]
    public async Task FreshGrantAtExpiryBoundary_IsRefusedAsEnded_AndALiveGrantReads()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "boundary-expiry-boundary");
        await world.SeedCounterAsync(null, "results", 5m, 50m);
        var ended = await world.GrantAsync();
        await world.Host.ExecuteSuperuserSqlAsync(
            "set session_replication_role = replica; update public.support_grant set expires_at = now() where id = @g",
            ("g", ended));

        var refused = await world.ReadUsageAsync();

        refused.Status.ShouldBe(HttpStatusCode.Forbidden);
        refused.ErrorCode.ShouldBe("support_grant_expired");
        refused.AccessHeader.ShouldBeNull();
        refused.Body.ShouldNotContain("\"metrics\"");
        (await world.UsageReadAuditAsync(ended)).ShouldBe(0L);

        // Positive control: another live grant for the same operator and organization opens the same route.
        var live = await world.GrantAsync();
        var allowed = await world.ReadUsageAsync();
        allowed.Status.ShouldBe(HttpStatusCode.OK, allowed.Body);
        allowed.AccessHeader.ShouldBe(live.ToString("D"));
        (await world.UsageReadAuditAsync(live)).ShouldBe(1L);
    }

    [Fact]
    public async Task UsageRoute_RefusesTenantAdminAndIsNotFoundOnThePublicSurface()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "boundary-usage-ingress");
        await world.SeedCounterAsync(null, "results", 11m, 50m);
        await world.GrantAsync();
        var path = $"/internal/operator/orgs/{world.Org:D}/usage";

        // Public/tenant ingress never exposes the operator route, with or without a staff cookie.
        using (var anonymous = await world.Tenant.GetAsync(path, Token))
        {
            anonymous.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await ErrorCodeAsync(anonymous)).ShouldBe("not_found");
        }

        using (var staffOnTenant = new HttpRequestMessage(HttpMethod.Get, path))
        {
            staffOnTenant.Headers.Add("Cookie", world.Signed.CookieHeader);
            using var response = await world.Tenant.SendAsync(staffOnTenant, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await ErrorCodeAsync(response)).ShouldBe("not_found");
        }

        // A tenant admin session is not an operator session on the operator ingress.
        using (var adminOnOperator = new HttpRequestMessage(HttpMethod.Get, path))
        {
            adminOnOperator.Headers.Add("Cookie", SessionCookieNames.Session + "=" + world.Admin.SessionCookie);
            adminOnOperator.Headers.Add("X-Evidgate-Org", world.Org.ToString("D"));
            using var response = await world.Client.SendAsync(adminOnOperator, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await ErrorCodeAsync(response)).ShouldBe("unauthenticated");
        }

        var control = await world.ReadUsageAsync();
        control.Status.ShouldBe(HttpStatusCode.OK, control.Body);
    }

    [Fact]
    public async Task UsageRead_WhenThePolicyQueryFails_ReturnsAnErrorNotZero()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var world = await OperatorUsageWorld.CreateAsync(dedicated, "boundary-usage-queryfail");
        var grant = await world.GrantAsync();
        await world.SeedCounterAsync(null, "results", 42m, 100m);
        await world.Host.ExecuteSuperuserSqlAsync(
            """
            create or replace function evidgate.operator_grant_usage_org() returns uuid
            language plpgsql stable security definer set search_path = '' as $$
            begin raise exception 'injected usage policy failure' using errcode = 'P0001'; end $$;
            """);

        var failed = await world.ReadUsageAsync();

        failed.Status.ShouldBe(HttpStatusCode.InternalServerError, failed.Body);
        failed.ErrorCode.ShouldBe("internal_error");
        failed.Body.ShouldNotContain("\"metrics\"");
        failed.Body.ShouldNotContain("\"results\"");
        failed.Body.ShouldNotContain("\"used\"");
        (await world.UsageReadAuditAsync(grant)).ShouldBe(0L, "the failed read is not audited as a read");
    }

    [Fact]
    public async Task PooledConnection_AlternatesA_BAndAnUnscopedRequest_WithoutLeakingContext()
    {
        using var world = await OperatorUsageWorld.CreateAsync(fixture, "boundary-pool-unscoped", ";Maximum Pool Size=1");
        await world.GrantAsync();
        var (orgB, _) = await world.AddOrgAsync("boundary-pool-unscoped-b");
        await world.GrantAsync(org: orgB);
        await world.SeedCounterAsync(null, "results", 41m, 100m);
        await world.SeedCounterAsync(null, "results", 97m, 100m, org: orgB);
        var source = world.Host.Services.GetRequiredService<OperatorDataSource>().Value!;

        var readA = await world.ReadUsageAsync();
        readA.Status.ShouldBe(HttpStatusCode.OK, readA.Body);
        UsageJson.Number(UsageJson.Metrics(readA.Json)["results"], "used").ShouldBe(41m);
        int pid;
        await using (var connection = await source.OpenConnectionAsync(Token))
        {
            pid = await BackendPidAsync(connection);
            await AssertNoGrantContextAsync(connection);
        }

        var readB = await world.ReadUsageAsync(orgB);
        readB.Status.ShouldBe(HttpStatusCode.OK, readB.Body);
        UsageJson.Number(UsageJson.Metrics(readB.Json)["results"], "used").ShouldBe(97m);
        await using (var connection = await source.OpenConnectionAsync(Token))
        {
            (await BackendPidAsync(connection)).ShouldBe(pid, "the pool reuses its one connection");
            await AssertNoGrantContextAsync(connection);
        }

        var unscoped = await world.ReadUsageAsync(Guid.CreateVersion7());
        unscoped.Status.ShouldBe(HttpStatusCode.Forbidden);
        unscoped.ErrorCode.ShouldBe("no_support_grant");
        unscoped.Body.ShouldNotContain("\"metrics\"");

        var again = await world.ReadUsageAsync();
        again.Status.ShouldBe(HttpStatusCode.OK, again.Body);
        UsageJson.Number(UsageJson.Metrics(again.Json)["results"], "used").ShouldBe(41m);
        await using (var connection = await source.OpenConnectionAsync(Token))
        {
            (await BackendPidAsync(connection)).ShouldBe(pid, "the same pooled connection serves the next read");
            await AssertNoGrantContextAsync(connection);
        }
    }

    private static async Task AssertNoGrantContextAsync(NpgsqlConnection connection)
    {
        foreach (var setting in new[]
        {
            "evidgate.support_grant_id", "evidgate.operator_user_id", "evidgate.org_id", "evidgate.project_id",
        })
        {
            (await ScalarAsync(connection, $"select coalesce(current_setting('{setting}', true), '')"))
                .ShouldBeEmpty(setting + " must not survive a request on a pooled connection");
        }

        (await ScalarAsync(connection, "select count(*)::text from public.quota_counter")).ShouldBe("0");
        (await ScalarAsync(connection, "select count(*)::text from public.usage_rollup")).ShouldBe("0");
        (await ScalarAsync(connection, "select count(*)::text from public.usage_plan_assignment")).ShouldBe("0");
    }

    private static async Task<int> BackendPidAsync(NpgsqlConnection connection) =>
        int.Parse(await ScalarAsync(connection, "select pg_backend_pid()::text"), System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<string> ScalarAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (string)(await command.ExecuteScalarAsync(Token))!;
    }

    private static void WorldHasNoProjectRows(UsageAnswer answer, OperatorUsageWorld world)
    {
        answer.Body.ShouldNotContain(world.First.ToString("D"));
        answer.Body.ShouldNotContain(world.Second.ToString("D"));
        foreach (var metric in answer.Json.GetProperty("metrics").EnumerateArray())
        {
            metric.TryGetProperty("projects", out _).ShouldBeFalse();
            metric.TryGetProperty("projects_status", out _).ShouldBeFalse();
        }
    }
}
