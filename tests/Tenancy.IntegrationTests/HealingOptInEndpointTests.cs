using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The healing opt-in API over the real host and a real PostgreSQL: two-person consent, the stale request window,
/// provider freeing on terminal states, member-only actors and tenant isolation.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class HealingOptInEndpointTests
{
    private readonly PostgresTenancyFixture _fixture;

    public HealingOptInEndpointTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    private sealed record World(
        TenancyApiFactory Api,
        WebApplicationFactory<Program> Host,
        HttpClient Client,
        DedicatedDatabase Database,
        Guid Requester,
        Guid Approver,
        Guid Triage,
        Guid Org,
        Guid Project,
        Guid OtherOrg,
        Guid OtherProject,
        Guid OtherTriage)
        : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            try
            {
                if (!ReferenceEquals(Host, Api))
                {
                    await Host.DisposeAsync();
                }

                await Api.DisposeAsync();
            }
            finally
            {
                await Database.DisposeAsync();
            }
        }
    }

    private Task<World> StartAsync(string provider = "mock") =>
        _fixture.StartDedicatedAsync(async database =>
        {
            var api = TenancyApiFactory.RealResolver(_fixture.AppConnectionString(database));
            WebApplicationFactory<Program> host = api.WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
                    {
                        ["EVIDGATE:Healing:Llm:Provider"] = provider,
                    }));
            });

            var client = host.CreateClient();
            var requester = Guid.CreateVersion7();
            var org = await CreateOrgAsync(client, requester, "optin-org");
            var project = await CreateProjectAsync(client, requester, org, "optin-project");
            var otherOrg = await CreateOrgAsync(client, requester, "optin-other");
            var otherProject = await CreateProjectAsync(client, requester, otherOrg, "optin-other-project");
            var approver = await SeedMemberAsync(database, org, "tenant_admin");
            var triage = await SeedMemberAsync(database, org, "qa_engineer");
            var otherTriage = await SeedMemberAsync(database, otherOrg, "qa_engineer");
            return new World(
                api, host, client, database, requester, approver, triage, org, project, otherOrg, otherProject, otherTriage);
        });

    private async Task<Guid> SeedMemberAsync(string database, Guid org, string role)
    {
        var user = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(database, ActiveMemberSql(org, user, role));
        await AssertRoleSeededAsync(_fixture, database, org, user, role);
        return user;
    }

    private static string ActiveMemberSql(Guid org, Guid user, string role)
    {
        var membership = Guid.CreateVersion7();
        var email = $"{role}-{user:N}@example.test";
        return $"""
            insert into public."user" (id, email) values ('{user:D}', '{email}');
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values ('{membership:D}', '{org:D}', '{user:D}', '{email}', 'active');
            insert into public.membership_role (id, org_id, membership_id, role_id)
            select gen_random_uuid(), '{org:D}', '{membership:D}', r.id
              from public.role r
             where r.code = '{role}' and r.org_id is null;
            """;
    }

    private static Action<HttpRequestHeaders> As(Guid user, Guid org) =>
        TenancyApiFactory.Resolved(user: user, orgHeader: org);

    private static Action<HttpRequestHeaders> Service(World world) =>
        TenancyApiFactory.Resolved(
            orgHeader: world.Org,
            serviceOrg: world.Org,
            serviceProject: world.Project,
            servicePermissions: ["healing:configure", "healing:triage"]);

    private static string Url(World world, Guid? org = null, string suffix = "") =>
        $"/v1/orgs/{org ?? world.Org}/healing/optin-requests{suffix}";

    private static object RequestBody(string provider = "mock", Guid? project = null) => project is { } p
        ? new { provider, scope = new { projects = new[] { p } } }
        : new { provider, scope = new { all = true } };

    private static Task<ApiAnswer> RequestAsync(World world, Action<HttpRequestHeaders>? caller = null, Guid? org = null, string provider = "mock", Guid? project = null) =>
        world.Client.SendAsync(HttpMethod.Post, Url(world, org), caller ?? As(world.Requester, org ?? world.Org),
            RequestBody(provider, project), NewKey());

    private static Task<ApiAnswer> ApproveAsync(World world, Guid id, bool acknowledged, Action<HttpRequestHeaders>? caller = null, Guid? org = null, string? key = null) =>
        world.Client.SendAsync(HttpMethod.Post, Url(world, org, $"/{id:D}/approve"),
            caller ?? As(world.Approver, org ?? world.Org),
            new { test_data_only_acknowledged = acknowledged }, key ?? NewKey());

    private static Task<ApiAnswer> RejectAsync(World world, Guid id, string reason, Action<HttpRequestHeaders>? caller = null, Guid? org = null) =>
        world.Client.SendAsync(HttpMethod.Post, Url(world, org, $"/{id:D}/reject"),
            caller ?? As(world.Approver, org ?? world.Org), new { reason }, NewKey());

    private static Task<ApiAnswer> RevokeAsync(World world, Guid id, string reason, Action<HttpRequestHeaders>? caller = null) =>
        world.Client.SendAsync(HttpMethod.Post, Url(world, null, $"/{id:D}/revoke"),
            caller ?? As(world.Approver, world.Org), new { reason }, NewKey());

    private static Task<ApiAnswer> ListAsync(World world, Action<HttpRequestHeaders>? caller = null, Guid? org = null) =>
        world.Client.SendAsync(HttpMethod.Get, Url(world, org) + "?limit=200",
            caller ?? As(world.Org == (org ?? world.Org) ? world.Triage : world.OtherTriage, org ?? world.Org));

    private async Task<Guid> SeedStaleRequestAsync(World world, string provider)
    {
        var id = Guid.CreateVersion7();
        await using var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database));
        await owner.ExecuteAsync(
            """
            insert into public.healing_optin
                (id, org_id, provider, scope, requested_by, requested_at, requested_expires_at)
            values (@id, @org_id, @provider, '{"all": true}'::jsonb, @requested_by,
                    now() - interval '2 hours', now() - interval '1 hour')
            """,
            ("id", id), ("org_id", world.Org), ("provider", provider), ("requested_by", world.Requester));
        await owner.CommitAsync();
        return id;
    }

    private async Task<string?> StateAsync(World world, Guid id)
    {
        await using var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database));
        return await owner.ScalarAsync<string>(
            "select state from public.healing_optin where id = @id", ("id", id));
    }

    [Fact]
    public async Task Requester_Cannot_Approve_And_Missing_Acknowledgement_Is_Refused()
    {
        await using var world = await StartAsync();
        var created = await RequestAsync(world);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var id = created.Id();

        var self = await ApproveAsync(world, id, true, As(world.Requester, world.Org));
        self.Status.ShouldBe(HttpStatusCode.Forbidden);
        self.ErrorCode.ShouldBe("approver_must_differ");

        var missing = await ApproveAsync(world, id, false);
        missing.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        missing.ErrorCode.ShouldBe("optin_invalid");

        var approved = await ApproveAsync(world, id, true);
        approved.Status.ShouldBe(HttpStatusCode.OK, approved.ErrorMessage);
        approved.Text("state").ShouldBe("active");
        approved.Text("provider").ShouldBe("mock");
        approved.Body.GetProperty("scope").GetProperty("all").GetBoolean().ShouldBeTrue();
        (await StateAsync(world, id)).ShouldBe("active");
    }

    [Fact]
    public async Task Aged_Request_Is_Never_Active_And_List_Shows_Expired_Without_Write()
    {
        await using var world = await StartAsync();
        var staleId = await SeedStaleRequestAsync(world, "mock");

        var list = await ListAsync(world);
        list.Status.ShouldBe(HttpStatusCode.OK, list.ErrorMessage);
        var items = list.Body.GetProperty("items");
        items.GetArrayLength().ShouldBe(1);
        items[0].GetProperty("id").GetGuid().ShouldBe(staleId);
        items[0].GetProperty("state").GetString().ShouldBe("expired");
        (await StateAsync(world, staleId)).ShouldBe("requested", "a list read must not write the expiry");

        var approve = await ApproveAsync(world, staleId, true);
        approve.Status.ShouldBe(HttpStatusCode.Conflict);
        approve.ErrorCode.ShouldBe("optin_not_requested");
        (await StateAsync(world, staleId)).ShouldBe("requested", "a refused command commits nothing");

        var created = await RequestAsync(world);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        (await StateAsync(world, staleId)).ShouldBe("expired");
    }

    [Fact]
    public async Task Reject_SelfWithdraw_LazyExpiry_And_Revoke_Free_The_Provider()
    {
        await using var world = await StartAsync();
        _ = await SeedStaleRequestAsync(world, "mock");

        var first = await RequestAsync(world);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var firstId = first.Id();

        var withdraw = await RejectAsync(world, firstId, "withdraw request", As(world.Requester, world.Org));
        withdraw.Status.ShouldBe(HttpStatusCode.OK, withdraw.ErrorMessage);
        withdraw.Text("state").ShouldBe("rejected");

        var second = await RequestAsync(world);
        second.Status.ShouldBe(HttpStatusCode.Created, second.ErrorMessage);
        var secondId = second.Id();

        var invalidReason = await RejectAsync(world, secondId, new string('A', 64));
        invalidReason.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        invalidReason.ErrorCode.ShouldBe("optin_invalid");

        var rejected = await RejectAsync(world, secondId, "not approved");
        rejected.Status.ShouldBe(HttpStatusCode.OK, rejected.ErrorMessage);

        var third = await RequestAsync(world);
        third.Status.ShouldBe(HttpStatusCode.Created, third.ErrorMessage);
        var thirdId = third.Id();
        var approved = await ApproveAsync(world, thirdId, true);
        approved.Status.ShouldBe(HttpStatusCode.OK, approved.ErrorMessage);

        var revoked = await RevokeAsync(world, thirdId, "provider retired");
        revoked.Status.ShouldBe(HttpStatusCode.OK, revoked.ErrorMessage);
        revoked.Text("state").ShouldBe("revoked");

        var fourth = await RequestAsync(world);
        fourth.Status.ShouldBe(HttpStatusCode.Created, fourth.ErrorMessage);

        var again = await RequestAsync(world);
        again.Status.ShouldBe(HttpStatusCode.Conflict);
        again.ErrorCode.ShouldBe("optin_already_requested");
    }

    [Fact]
    public async Task Concurrent_Approvals_And_Concurrent_Requests_Leave_One_Live_Row()
    {
        await using var world = await StartAsync();
        var created = await RequestAsync(world);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var id = created.Id();

        var approvals = await Task.WhenAll(
            ApproveAsync(world, id, true, key: NewKey()),
            ApproveAsync(world, id, true, key: NewKey()));
        approvals.Count(a => a.Status == HttpStatusCode.OK).ShouldBe(1);
        approvals.Count(a => a.Status == HttpStatusCode.Conflict).ShouldBe(1);

        await using var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database));
        (await owner.ScalarAsync<long>(
            "select count(*) from public.healing_optin where org_id = @org and state = 'active'",
            ("org", world.Org))).ShouldBe(1);

        await using var fresh = await StartAsync();
        var requests = await Task.WhenAll(RequestAsync(fresh), RequestAsync(fresh));
        requests.Count(a => a.Status == HttpStatusCode.Created).ShouldBe(1);
        requests.Count(a => a.Status == HttpStatusCode.Conflict).ShouldBe(1);
        await using var freshOwner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(fresh.Database));
        (await freshOwner.ScalarAsync<long>(
            "select count(*) from public.healing_optin where org_id = @org and state in ('requested', 'active')",
            ("org", fresh.Org))).ShouldBe(1);
    }

    [Fact]
    public async Task Agent_And_Ci_Service_Identities_Are_Refused_On_All_Four_Commands()
    {
        await using var world = await StartAsync();
        var created = await RequestAsync(world);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var id = created.Id();

        var request = await RequestAsync(world, Service(world));
        var approve = await ApproveAsync(world, id, true, Service(world));
        var reject = await RejectAsync(world, id, "service", Service(world));
        var revoke = await RevokeAsync(world, id, "service", Service(world));

        foreach (var answer in new[] { request, approve, reject, revoke })
        {
            answer.Status.ShouldBe(HttpStatusCode.Forbidden);
            answer.ErrorCode.ShouldBe("forbidden");
        }
    }

    [Fact]
    public async Task Cross_Tenant_Read_And_Write_Give_Nothing()
    {
        await using var world = await StartAsync();
        var other = await RequestAsync(world, As(world.Requester, world.OtherOrg), world.OtherOrg);
        other.Status.ShouldBe(HttpStatusCode.Created, other.ErrorMessage);
        var otherId = other.Id();

        // The path org decides the tenant; a caller with no membership there gets 403.
        var nonMember = await ListAsync(world, As(world.Triage, world.Org), world.OtherOrg);
        nonMember.Status.ShouldBe(HttpStatusCode.Forbidden);

        var foreignApprove = await ApproveAsync(world, otherId, true);
        foreignApprove.Status.ShouldBe(HttpStatusCode.NotFound);

        var ownList = await ListAsync(world);
        ownList.Status.ShouldBe(HttpStatusCode.OK, ownList.ErrorMessage);
        ownList.Body.GetProperty("items").GetArrayLength().ShouldBe(0);

        var otherList = await ListAsync(world, org: world.OtherOrg);
        otherList.Status.ShouldBe(HttpStatusCode.OK, otherList.ErrorMessage);
        otherList.Body.GetProperty("items").GetArrayLength().ShouldBe(1);

        var foreignProject = await RequestAsync(world, project: world.OtherProject);
        foreignProject.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        foreignProject.ErrorCode.ShouldBe("optin_invalid");
    }
}
