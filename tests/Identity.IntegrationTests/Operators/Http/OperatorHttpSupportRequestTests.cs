using System.Net;
using System.Text.Json;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.OperatorHttpSupportHelpers;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>Rows 3, 8 and the support_access security events across request, approve, revoke and read.</summary>
[Trait("Category", "Docker")]
public sealed class OperatorHttpSupportRequestTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<long> GrantCountAsync(OperatorHttpTestHost host, Guid org)
    {
        await using var connection = new Npgsql.NpgsqlConnection(host.Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from public.support_grant where org_id = @org";
        command.Parameters.AddWithValue("org", org);
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    [Fact]
    public async Task AdminWithTheOperatorsGoogleIdentity_CannotApproveThroughTheRoute_AnotherAdminCan()
    {
        using var host = CreateHost(fixture);
        using var tenantClient = host.CreateTenantClient();
        var org = await SeedOrgAsync(host, "separation");
        var project = await SeedProjectAsync(host, org, "separation-project");
        var subject = "op-sep-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var filed = await FileAsync(client, signed, org, [project]);
        filed.Status.ShouldBe(HttpStatusCode.Created, filed.Body);
        filed.GrantId.ShouldNotBeNull();

        var sameAdmin = await MemberWithOperatorIdentityAsync(host, tenantClient, org, project, subject);
        using (var refused = await ApproveAsync(tenantClient, sameAdmin, filed.GrantId!.Value))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await ErrorCodeAsync(refused)).ShouldBe("approver_must_differ");
        }

        var otherAdmin = await host.SignInMemberAsync(tenantClient, org, project);
        using var approved = await ApproveAsync(tenantClient, otherAdmin, filed.GrantId!.Value);
        approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync(Token));
        (await SecurityEventCountAsync(host, org, "grant_requested")).ShouldBe(1L);
        (await SecurityEventCountAsync(host, org, "approved")).ShouldBe(1L);
    }

    [Theory]
    [InlineData("too_long")]
    [InlineData("unknown_scope")]
    [InlineData("write_scope")]
    [InlineData("foreign_project")]
    [InlineData("open_cap")]
    [InlineData("secret_reason")]
    public async Task InvalidRequest_ReturnsClosedCode_AndWritesNoGrant(string scenario)
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "invalid-" + scenario[..Math.Min(6, scenario.Length)]);
        var otherOrg = await SeedOrgAsync(host, "invalid-other");
        var project = await SeedProjectAsync(host, org, "invalid-project");
        var foreign = await SeedProjectAsync(host, otherOrg, "foreign-project");
        var subject = "op-invalid-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var operatorId = await host.OperatorIdAsync(subject);
        var expected = (HttpStatusCode)422;
        var expectedCode = string.Empty;
        SupportAnswer answer;

        switch (scenario)
        {
            case "too_long":
                expectedCode = "grant_window_too_long";
                answer = await FileAsync(client, signed, org, [project],
                    expiresAt: DateTimeOffset.UtcNow.AddHours(73));
                break;
            case "unknown_scope":
                expectedCode = "scope_not_allowed";
                answer = await FileAsync(client, signed, org, [project], scope: "case:read");
                break;
            case "write_scope":
                expectedCode = "scope_not_allowed";
                answer = await FileAsync(client, signed, org, [project], scope: "project:write");
                break;
            case "foreign_project":
                expected = HttpStatusCode.NotFound;
                expectedCode = "not_found";
                answer = await FileAsync(client, signed, org, [foreign]);
                break;
            case "open_cap":
                expected = HttpStatusCode.Conflict;
                expectedCode = "too_many_open_requests";
                for (var i = 0; i < 20; i++)
                {
                    await SeedGrantAsync(host, org, operatorId, [project], state: "requested");
                }

                answer = await FileAsync(client, signed, org, [project]);
                break;
            default:
                expectedCode = "secret_value_detected";
                var reason = "see gh" + "p_" + "0123456789abcdefghij" + "ABCDEFGHIJ456789";
                answer = await FileAsync(client, signed, org, [project], reason: reason);
                break;
        }

        answer.Status.ShouldBe(expected, answer.Body);
        answer.ErrorCode.ShouldBe(expectedCode);
        (await GrantCountAsync(host, org)).ShouldBe(scenario == "open_cap" ? 20L : 0L);
    }

    [Fact]
    public async Task SameIdempotencyKey_ReplaysSameGrant_AndOtherBodyIsConflict()
    {
        using var host = CreateHost(fixture);
        var org = await SeedOrgAsync(host, "replay");
        var project = await SeedProjectAsync(host, org, "replay-project");
        var (client, signed) = await SignInOperatorAsync(host);
        var key = Guid.CreateVersion7().ToString("D");
        var expires = DateTimeOffset.UtcNow.AddHours(2);

        var first = await FileAsync(client, signed, org, [project], key, expiresAt: expires);
        first.Status.ShouldBe(HttpStatusCode.Created, first.Body);
        first.GrantId.ShouldNotBeNull();

        var replay = await FileAsync(client, signed, org, [project], key, expiresAt: expires);
        replay.Status.ShouldBe(HttpStatusCode.Created, replay.Body);
        replay.GrantId.ShouldBe(first.GrantId);

        var conflict = await FileAsync(client, signed, org, [project], key, reason: "a different reason",
            expiresAt: expires);
        conflict.Status.ShouldBe(HttpStatusCode.Conflict, conflict.Body);
        conflict.ErrorCode.ShouldBe("idempotency_conflict");
        (await GrantCountAsync(host, org)).ShouldBe(1L);
    }

    [Fact]
    public async Task SupportAccessEvents_CoverRequestApproveReadRefusedAndRevoke()
    {
        using var host = CreateHost(fixture);
        using var tenantClient = host.CreateTenantClient();
        var org = await SeedOrgAsync(host, "events");
        var project = await SeedProjectAsync(host, org, "events-project");
        var ungranted = await SeedProjectAsync(host, org, "events-ungranted");
        var (client, signed) = await SignInOperatorAsync(host);
        var filed = await FileAsync(client, signed, org, [project]);
        filed.Status.ShouldBe(HttpStatusCode.Created, filed.Body);
        var grant = filed.GrantId!.Value;
        var admin = await host.SignInMemberAsync(tenantClient, org, project);

        using (var approved = await ApproveAsync(tenantClient, admin, grant))
        {
            approved.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using (var read = await GetProjectsAsync(client, signed, org))
        {
            read.StatusCode.ShouldBe(HttpStatusCode.OK);
            var body = await read.Content.ReadAsStringAsync(Token);
            body.ShouldContain(project.ToString("D"));
            body.ShouldNotContain(ungranted.ToString("D"));
        }

        using (var revoked = await RevokeAsync(tenantClient, admin, grant))
        {
            revoked.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using (var refused = await GetProjectsAsync(client, signed, org))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await ErrorCodeAsync(refused)).ShouldBe("support_grant_expired");
        }

        (await SecurityEventCountAsync(host, org)).ShouldBe(5L);
        (await SecurityEventCountAsync(host, org, "grant_requested")).ShouldBe(1L);
        (await SecurityEventCountAsync(host, org, "approved")).ShouldBe(1L);
        (await SecurityEventCountAsync(host, org, "read")).ShouldBe(2L);
        (await SecurityEventCountAsync(host, org, "revoked")).ShouldBe(1L);
    }

}
