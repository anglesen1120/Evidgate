using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Identity.Sessions.Http;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.TenantDirectoryTestSupport;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// The directory is open to any signed-in staff operator only: no assurance, no ended session, no tenant
/// credential (admin or billing-role-only), no machine token and no public ingress reaches it.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TenantDirectoryRefusalTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string NewSubject() => "op-dir-refusal-" + Guid.CreateVersion7().ToString("N");

    private static OperatorHttpTestHost CreateTenantHost(DatabaseFixture database) =>
        CreateHost(
            database,
            tenantSurface: true,
            clockStart: DateTimeOffset.UtcNow,
            assuranceCheckedOn: DateOnly.FromDateTime(DateTime.UtcNow));

    [Fact]
    public async Task Directory_WithoutAssurance_RefusesSignInAndTheRoute()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        var subject = NewSubject();
        using var without = CreateHost(dedicated, includeAssurance: false);
        await without.SeedOperatorAsync(subject);
        using var refusedClient = without.CreateOperatorClient();

        using (var start = await refusedClient.GetAsync("/internal/operator/auth/start", Token))
        {
            start.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        using (var route = await refusedClient.GetAsync("/internal/operator/orgs", Token))
        {
            route.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await OperatorHttpSupportHelpers.ErrorCodeAsync(route)).ShouldBe("unauthenticated");
        }

        (await DirectoryAuditCountAsync(dedicated)).ShouldBe(0L);

        // Positive control: the same operator on a host that records assurance signs in and reads the directory.
        using var assured = CreateHost(dedicated);
        await assured.SeedOperatorAsync(subject);
        using var client = assured.CreateOperatorClient();
        var signed = await assured.SignInAsync(client, subject);
        (await GetOrgsAsync(client, signed)).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Directory_AfterSignOut_RefusesAReplayedSession()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(dedicated);
        var subject = NewSubject();
        var (client, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host, subject);
        (await GetOrgsAsync(client, signed)).Status.ShouldBe(HttpStatusCode.OK);

        using (var signOut = new HttpRequestMessage(HttpMethod.Post, "/internal/operator/session/sign-out"))
        {
            signOut.Headers.Add("Cookie", signed.CookieHeader);
            signOut.Headers.Add("Origin", OperatorHttpTestHost.Origin);
            signOut.Headers.Add("X-XSRF-TOKEN", signed.XsrfToken);
            using var ended = await client.SendAsync(signOut, Token);
            ended.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var replayed = await GetOrgsAsync(client, signed);

        replayed.Status.ShouldBe(HttpStatusCode.Unauthorized);
        replayed.ErrorCode.ShouldBe("unauthenticated");
        (await DirectoryAuditRowsAsync(dedicated, await host.OperatorIdAsync(subject))).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Directory_RefusesTenantAdminBillingRoleOnlyAndMachineCredentials()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        var (org, project) = await dedicated.SeedProjectAsync(cancellationToken: Token);
        using var host = CreateTenantHost(dedicated);
        var subject = NewSubject();
        await host.SeedOperatorAsync(subject);
        using var operatorClient = host.CreateOperatorClient();
        var staff = await host.SignInAsync(operatorClient, subject);
        using var tenantClient = host.CreateTenantClient();
        var admin = await host.SignInMemberAsync(tenantClient, org, project, "tenant_admin");

        // Positive controls: the staff session reads the directory and the tenant cookie opens its own route.
        var control = await GetOrgsAsync(operatorClient, staff);
        AssertDirectoryPageShape(control).EnumerateArray()
            .Select(item => item.GetProperty("id").GetString()).ShouldContain(org.ToString("D"));
        using (var tenantOk = await tenantClient.SendAsync(
                   OperatorHttpTenantCredentials.Request(HttpMethod.Get, $"/v1/orgs/{org:D}", admin), Token))
        {
            tenantOk.StatusCode.ShouldBe(HttpStatusCode.OK, await tenantOk.Content.ReadAsStringAsync(Token));
        }

        await AssertOperatorRefusedAsync(operatorClient, "tenant admin session", request =>
        {
            request.Headers.Add("Cookie", SessionCookieNames.Session + "=" + admin.SessionCookie);
            request.Headers.Add("X-Evidgate-Org", org.ToString("D"));
        });

        var credentials = await OperatorHttpTenantCredentials.MintAsync(
            tenantClient, admin, host.Clock.GetUtcNow().AddDays(180));
        await AssertOperatorRefusedAsync(
            operatorClient, "ci_producer token", request => request.Headers.Add("Authorization", "Bearer " + credentials.CiToken));
        await AssertOperatorRefusedAsync(
            operatorClient, "project API token", request => request.Headers.Add("Authorization", "Bearer " + credentials.ApiToken));

        await LeaveOnlyABillingRoleAsync(host, org, admin.UserId);
        using (var stillSignedIn = await tenantClient.SendAsync(
                   OperatorHttpTenantCredentials.Request(HttpMethod.Get, $"/v1/orgs/{org:D}", admin), Token))
        {
            stillSignedIn.StatusCode.ShouldNotBe(
                HttpStatusCode.Unauthorized, "the billing-role member's tenant session must stay authenticated");
        }

        await AssertOperatorRefusedAsync(operatorClient, "billing-role-only tenant member", request =>
        {
            request.Headers.Add("Cookie", SessionCookieNames.Session + "=" + admin.SessionCookie);
            request.Headers.Add("X-Evidgate-Org", org.ToString("D"));
        });

        (await DirectoryAuditRowsAsync(dedicated, await host.OperatorIdAsync(subject))).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Directory_PublicIngress_AnswersNotFound()
    {
        await using var dedicated = await fixture.CreateDedicatedAsync(Token);
        var (org, project) = await dedicated.SeedProjectAsync(cancellationToken: Token);
        using var host = CreateTenantHost(dedicated);
        var subject = NewSubject();
        await host.SeedOperatorAsync(subject);
        using var operatorClient = host.CreateOperatorClient();
        var staff = await host.SignInAsync(operatorClient, subject);
        using var tenantClient = host.CreateTenantClient();
        _ = await host.SignInMemberAsync(tenantClient, org, project, "tenant_admin");

        using (var anonymous = await tenantClient.GetAsync("/internal/operator/orgs", Token))
        {
            anonymous.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await OperatorHttpSupportHelpers.ErrorCodeAsync(anonymous)).ShouldBe("not_found");
        }

        using (var withStaffCookie = new HttpRequestMessage(HttpMethod.Get, "/internal/operator/orgs"))
        {
            withStaffCookie.Headers.Add("Cookie", staff.CookieHeader);
            using var response = await tenantClient.SendAsync(withStaffCookie, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await OperatorHttpSupportHelpers.ErrorCodeAsync(response)).ShouldBe("not_found");
        }

        (await GetOrgsAsync(operatorClient, staff)).Status.ShouldBe(HttpStatusCode.OK);
    }

    private static async Task AssertOperatorRefusedAsync(
        HttpClient client, string credential, Action<HttpRequestMessage> present)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/operator/orgs");
        present(request);
        using var response = await client.SendAsync(request, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, credential);
        (await OperatorHttpSupportHelpers.ErrorCodeAsync(response)).ShouldBe("unauthenticated", credential);
    }

    // The evaluator filters staff permissions out of a member, so the effective grant is empty; the session
    // still names a real active member carrying a billing permission code.
    private static async Task LeaveOnlyABillingRoleAsync(OperatorHttpTestHost host, Guid org, Guid userId)
    {
        var role = Guid.CreateVersion7();
        await host.ExecuteOwnerSqlAsync(
            "insert into public.role (id, org_id, code, name, is_builtin, kind) "
            + "values (@id, @org, @code, 'Billing reader', false, 'member')",
            ("id", role), ("org", org), ("code", "billing_reader_" + role.ToString("N")[..8]));
        await host.ExecuteOwnerSqlAsync(
            "insert into public.role_permission (id, org_id, role_id, permission_code) "
            + "values (@id, @org, @role, 'billing:read')",
            ("id", Guid.CreateVersion7()), ("org", org), ("role", role));
        await host.ExecuteOwnerSqlAsync(
            "delete from public.membership_role where org_id = @org and membership_id in "
            + "(select id from public.membership where user_id = @user and org_id = @org)",
            ("org", org), ("user", userId));
        await host.ExecuteOwnerSqlAsync(
            """
            insert into public.membership_role (id, org_id, membership_id, role_id, granted_at, created_at, updated_at, version)
            select gen_random_uuid(), @org, m.id, @role, now(), now(), now(), 1
              from public.membership m
             where m.user_id = @user and m.org_id = @org
            """,
            ("org", org), ("user", userId), ("role", role));
    }
}
