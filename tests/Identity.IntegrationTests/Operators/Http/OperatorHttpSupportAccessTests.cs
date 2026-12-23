using System.Net;
using System.Text.Json;
using Npgsql;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.OperatorHttpSupportHelpers;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Rows 1, 2, 6 and 7: a support grant admits one project and every read is audited.</summary>
[Trait("Category", "Docker")]
public sealed class OperatorHttpSupportAccessTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GrantedRead_SeesOnlyTheGrantedProjectAndNoOtherOrg()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "granted");
        var otherOrg = await SeedOrgAsync(host, "other");
        var granted = await SeedProjectAsync(host, org, "granted-project");
        var other = await SeedProjectAsync(host, org, "other-project");
        var otherOrgProject = await SeedProjectAsync(host, otherOrg, "foreign-project");
        var subject = "op-granted-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        await SeedGrantAsync(host, org, operatorId, [granted]);

        using var response = await GetProjectsAsync(client, signed, org);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync(Token);
        body.ShouldContain(granted.ToString("D"));
        body.ShouldNotContain(other.ToString("D"));
        body.ShouldNotContain(otherOrgProject.ToString("D"));
        response.Headers.GetValues("X-Evidgate-Support-Access").ShouldNotBeEmpty();

        using var foreign = await GetProjectsAsync(client, signed, otherOrg);
        foreign.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(foreign)).ShouldBe("no_support_grant");
    }

    [Theory]
    [InlineData("none", HttpStatusCode.Forbidden, "no_support_grant")]
    [InlineData("requested", HttpStatusCode.Forbidden, "no_support_grant")]
    [InlineData("revoked", HttpStatusCode.Forbidden, "support_grant_expired")]
    [InlineData("expired", HttpStatusCode.Forbidden, "support_grant_expired")]
    [InlineData("other_operator", HttpStatusCode.Forbidden, "no_support_grant")]
    [InlineData("disabled", HttpStatusCode.Unauthorized, "unauthenticated")]
    public async Task ClosedGrant_ReturnsCodeAndZeroRowsWithoutSupportReadAudit(
        string scenario, HttpStatusCode expectedStatus, string expectedCode)
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "closed-" + scenario[..Math.Min(5, scenario.Length)]);
        var project = await SeedProjectAsync(host, org, "closed-project");
        var subject = "op-" + scenario + "-" + Guid.CreateVersion7().ToString("N")[..8];
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        if (scenario is "requested" or "revoked" or "expired")
        {
            await SeedGrantAsync(host, org, operatorId, [project], scenario);
        }
        else if (scenario == "other_operator")
        {
            var other = "op-other-" + Guid.CreateVersion7().ToString("N")[..8];
            await host.SeedOperatorAsync(other);
            await SeedGrantAsync(host, org, await host.OperatorIdAsync(other), [project]);
        }
        else if (scenario == "disabled")
        {
            await SeedGrantAsync(host, org, operatorId, [project]);
            await host.DisableOperatorAsync(subject);
        }

        using var response = await GetProjectsAsync(client, signed, org);
        response.StatusCode.ShouldBe(expectedStatus);
        (await ErrorCodeAsync(response)).ShouldBe(expectedCode);
        var body = await response.Content.ReadAsStringAsync(Token);
        body.ShouldNotContain(project.ToString("D"));
        (await AuditCountAsync(host, org)).ShouldBe(0L, "a refused request writes no support.read audit row");
    }

    [Fact]
    public async Task GrantRevokedOrExpiredBetweenRequests_RefusesTheSecondWithoutNewAudit()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "between");
        var project = await SeedProjectAsync(host, org, "between-project");
        var subject = "op-between-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        var grant = await SeedGrantAsync(host, org, operatorId, [project]);

        using (var first = await GetProjectsAsync(client, signed, org))
        {
            first.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await host.ExecuteSuperuserSqlAsync(
            "set session_replication_role = replica; update public.support_grant set revoked_at = now() where id = @g",
            ("g", grant));
        using (var revoked = await GetProjectsAsync(client, signed, org))
        {
            revoked.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await ErrorCodeAsync(revoked)).ShouldBe("support_grant_expired");
        }

        (await AuditCountAsync(host, org)).ShouldBe(1L);

        var second = await SeedGrantAsync(host, org, operatorId, [project]);
        using (var again = await GetProjectsAsync(client, signed, org))
        {
            again.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await host.ExecuteSuperuserSqlAsync(
            "set session_replication_role = replica; update public.support_grant set expires_at = now() where id = @g",
            ("g", second));
        using (var expired = await GetProjectsAsync(client, signed, org))
        {
            expired.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await ErrorCodeAsync(expired)).ShouldBe("support_grant_expired");
        }

        (await AuditCountAsync(host, org)).ShouldBe(2L);
    }

    [Fact]
    public async Task GrantedRead_WritesOneAuditRowVisibleInTheTenantAuditApi()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "audit");
        var project = await SeedProjectAsync(host, org, "audit-project");
        var subject = "op-audit-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        var grant = await SeedGrantAsync(host, org, operatorId, [project]);

        using (var response = await GetProjectsAsync(client, signed, org))
        {
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await AuditCountAsync(host, org)).ShouldBe(1L);
        (await SupportReadAuditCountAsync(host, org, grant, operatorId)).ShouldBe(1L);

        using var tenantClient = host.CreateTenantClient();
        var admin = await host.SignInMemberAsync(tenantClient, org, project);
        using var audit = await tenantClient.SendAsync(
            OperatorHttpTenantCredentials.Request(
                HttpMethod.Get, $"/v1/orgs/{org:D}/audit?action=support.read", admin),
            Token);
        audit.StatusCode.ShouldBe(HttpStatusCode.OK, await audit.Content.ReadAsStringAsync(Token));
        var body = await audit.Content.ReadAsStringAsync(Token);
        body.ShouldContain("support.read");
        body.ShouldContain(grant.ToString("D"));
    }

    [Fact]
    public async Task ForcedAuditWriteFailure_ReturnsNoDataAndNoAuditRow()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(dedicated);
        var org = await SeedOrgAsync(host, "auditfail");
        var project = await SeedProjectAsync(host, org, "auditfail-project");
        var subject = "op-auditfail-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        await SeedGrantAsync(host, org, operatorId, [project]);
        await host.ExecuteOwnerSqlAsync(
            """
            create or replace function public.reject_support_read_audit() returns trigger
            language plpgsql as $$ begin raise exception 'forced audit write failure'; end $$;
            create trigger reject_support_read_audit before insert on public.audit_log
              for each row execute function public.reject_support_read_audit();
            """);

        HttpStatusCode? status = null;
        string body;
        try
        {
            using var response = await GetProjectsAsync(client, signed, org);
            status = response.StatusCode;
            body = await response.Content.ReadAsStringAsync(Token);
        }
        catch (Exception exception)
        {
            body = exception.ToString();
        }

        body.ShouldNotContain(project.ToString("D"));
        body.ShouldNotContain("auditfail-project");
        if (status is not null)
        {
            ((int)status.Value).ShouldBeGreaterThanOrEqualTo(400);
        }

        (await AuditCountAsync(host, org)).ShouldBe(0L);
    }

    [Fact]
    public async Task SupportReadThroughTheScopeFactory_WritesAuditAtCommitOrThrowsEnded()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "commitrace");
        var project = await SeedProjectAsync(host, org, "commitrace-project");
        var subject = "op-race-" + Guid.CreateVersion7().ToString("N");
        await host.SeedOperatorAsync(subject);
        var operatorId = await host.OperatorIdAsync(subject);
        var grant = await SeedGrantAsync(host, org, operatorId, [project]);

        await using var dataSource = NpgsqlDataSource.Create(fixture.OperatorConnectionString);
        var accessor = new Evidgate.BuildingBlocks.Persistence.Tenancy.SupportReadAccessor();
        var factory = new Evidgate.BuildingBlocks.Persistence.Tenancy.NpgsqlTenantScopeFactory(dataSource, accessor);
        accessor.Publish(new Evidgate.BuildingBlocks.Persistence.Tenancy.SupportReadGrant(
            operatorId, grant, org, "project:read", "organization", null, dataSource));
        await using (var scope = await factory.BeginAsync(org, null, false, Token))
        {
            await using var command = scope.Connection.CreateCommand();
            command.Transaction = scope.Transaction;
            command.CommandText = "select count(*)::int from public.project";
            ((int)(await command.ExecuteScalarAsync(Token))!).ShouldBe(1);
            await host.ExecuteSuperuserSqlAsync(
                "set session_replication_role = replica; update public.support_grant set expires_at = now() - interval '1 second' where id = @g",
                ("g", grant));
            var error = await Should.ThrowAsync<Evidgate.BuildingBlocks.Persistence.Tenancy.SupportGrantEndedException>(
                () => scope.CommitAsync(Token));
            error.Message.ShouldContain("support grant ended");
        }

        (await AuditCountAsync(host, org)).ShouldBe(0L, "the read and its audit row roll back together");
    }
}
