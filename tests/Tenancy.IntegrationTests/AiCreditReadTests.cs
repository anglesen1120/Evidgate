using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// <c>GET /v1/orgs/{o}/ai-credit</c> over the real host and a real PostgreSQL: the account-less answer is null with
/// its reason, a metered project sums its calls, an unmetered call nulls the group's cost, a stale month reads 0,
/// and another tenant's rows never appear.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiCreditReadTests
{
    private readonly PostgresTenancyFixture _fixture;

    public AiCreditReadTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    private sealed record World(
        TenancyApiFactory Api,
        WebApplicationFactory<Program> Host,
        HttpClient Client,
        DedicatedDatabase Database,
        Guid User,
        Guid Org,
        Guid Project,
        Guid OtherOrg,
        Guid OtherProject,
        Guid OtherAdmin,
        Guid Viewer)
        : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            if (!ReferenceEquals(Host, Api))
            {
                await Host.DisposeAsync();
            }

            await Api.DisposeAsync();
            await Database.DisposeAsync();
        }
    }

    private Task<World> StartAsync() =>
        _fixture.StartDedicatedAsync(async database =>
        {
            var api = TenancyApiFactory.RealResolver(_fixture.AppConnectionString(database));
            WebApplicationFactory<Program> host = api;
            var client = host.CreateClient();
            var user = Guid.CreateVersion7();
            var org = await CreateOrgAsync(client, user, Unique.Slug("credit"));
            var project = await CreateProjectAsync(client, user, org, "checkout");
            var otherOrg = await CreateOrgAsync(client, user, Unique.Slug("credit-other"));
            var otherProject = await CreateProjectAsync(client, user, otherOrg, "billing");
            var otherAdmin = await AddMemberAsync(_fixture, database, otherOrg, "tenant_admin");
            var viewer = await AddMemberAsync(_fixture, database, org, "viewer");

            return new World(api, host, client, database, user, org, project, otherOrg, otherProject, otherAdmin, viewer);
        });

    private static Action<HttpRequestHeaders> As(Guid user, Guid org) =>
        TenancyApiFactory.Resolved(user: user, orgHeader: org);

    private static string Url(Guid org) => $"/v1/orgs/{org:D}/ai-credit";

    private static Task<ApiAnswer> GetAsync(World world, Guid org, Guid? user = null) =>
        world.Client.SendAsync(HttpMethod.Get, Url(org), As(user ?? world.User, org));

    private async Task SeedAccountAsync(
        World world,
        Guid org,
        long balanceMicro = 5_000,
        long reservedMicro = 300,
        long? periodCapMicro = null,
        bool stalePeriod = false)
    {
        var cap = periodCapMicro is { } value ? value.ToString(CultureInfo.InvariantCulture) : "null";
        var periodStart = stalePeriod
            ? "(date_trunc('month', now() at time zone 'utc') - interval '1 month')::date"
            : "date_trunc('month', now() at time zone 'utc')::date";

        // The account guard lets only the owner role seed a balance; a non-empty account starts through it.
        await using var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database.Name));
        await owner.ExecuteAsync($"""
            insert into public.ai_credit_account
                (id, org_id, balance_micro, reserved_micro, period_cap_micro, period_start, period_spent_micro)
            values ('{Guid.CreateVersion7()}', '{org}', {balanceMicro}, {reservedMicro}, {cap}, {periodStart}, 700)
            """);
        await owner.CommitAsync();
    }

    private Task SeedCallAsync(
        World world,
        Guid org,
        Guid project,
        long? costMicro,
        bool previousMonth = false,
        string status = "ok")
    {
        var cost = costMicro is { } value ? value.ToString(CultureInfo.InvariantCulture) : "null";
        var createdAt = previousMonth
            ? "(date_trunc('month', now() at time zone 'utc') - interval '1 day') at time zone 'utc'"
            : "now()";

        return _fixture.ExecuteAsync(world.Database, $"""
            insert into public.healing_llm_call
                (id, org_id, project_id, purpose, model, prompt_version, status, cost_micro, created_at)
            values ('{Guid.CreateVersion7()}', '{org}', '{project}', 'authoring_generation', 'test-model', 'v1', '{status}',
                    {cost}, {createdAt})
            """);
    }

    private Task<string> CurrentPeriodStartAsync(World world) =>
        _fixture.ScalarAsync<string>(world.Database, "select to_char(now() at time zone 'utc', 'YYYY-MM-01')");

    private static void ShouldBeNull(JsonElement body, string name) =>
        body.GetProperty(name).ValueKind.ShouldBe(JsonValueKind.Null, $"{name} must be an explicit null");

    [Fact]
    public async Task No_Account_Answers_Nulls_With_Reason()
    {
        await using var world = await StartAsync();

        var answer = await GetAsync(world, world.Org);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var body = answer.Body;
        foreach (var name in new[] { "balance_micro", "reserved_micro", "period_cap_micro", "period_spent_micro", "period_start", "usage" })
        {
            ShouldBeNull(body, name);
        }

        body.GetProperty("unavailable_reason").GetString().ShouldBe("no_ai_credit_account");
    }

    [Fact]
    public async Task Account_With_Calls_Groups_Metered_And_Unmetered_Projects()
    {
        await using var world = await StartAsync();
        var meteredProject = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("metered"));
        await SeedAccountAsync(world, world.Org, balanceMicro: 5_000, reservedMicro: 300);
        await SeedCallAsync(world, world.Org, meteredProject, costMicro: 250);
        await SeedCallAsync(world, world.Org, meteredProject, costMicro: 50);
        await SeedCallAsync(world, world.Org, world.Project, costMicro: 100);
        await SeedCallAsync(world, world.Org, world.Project, costMicro: null);
        // A refused call is not a call: it is counted neither as a call nor allowed to blank the group's cost.
        await SeedCallAsync(world, world.Org, world.Project, costMicro: 777, status: "blocked_no_optin");
        await SeedCallAsync(world, world.Org, meteredProject, costMicro: 999, previousMonth: true);

        var answer = await GetAsync(world, world.Org);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var body = answer.Body;
        body.GetProperty("balance_micro").GetInt64().ShouldBe(5_000);
        body.GetProperty("reserved_micro").GetInt64().ShouldBe(300);
        ShouldBeNull(body, "period_cap_micro");
        body.GetProperty("period_spent_micro").GetInt64().ShouldBe(700);
        body.GetProperty("period_start").GetString().ShouldBe(await CurrentPeriodStartAsync(world));
        ShouldBeNull(body, "unavailable_reason");

        var usage = body.GetProperty("usage").EnumerateArray()
            .ToDictionary(item => item.GetProperty("project_id").GetGuid());
        usage.Keys.OrderBy(id => id).ShouldBe(new[] { world.Project, meteredProject }.OrderBy(id => id));

        var metered = usage[meteredProject];
        metered.GetProperty("calls").GetInt64().ShouldBe(2);
        metered.GetProperty("cost_micro").GetInt64().ShouldBe(300);
        ShouldBeNull(metered, "unavailable_reason");

        var unmetered = usage[world.Project];
        unmetered.GetProperty("calls").GetInt64().ShouldBe(2);
        ShouldBeNull(unmetered, "cost_micro");
        unmetered.GetProperty("unavailable_reason").GetString().ShouldBe("unmetered_calls");
    }

    [Fact]
    public async Task Account_With_Ceiling_Reports_Cap_And_Stale_Period_Reads_Zero()
    {
        await using var world = await StartAsync();
        await SeedAccountAsync(world, world.Org, balanceMicro: 1_000, reservedMicro: 0, periodCapMicro: 9_000, stalePeriod: true);

        var answer = await GetAsync(world, world.Org);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var body = answer.Body;
        body.GetProperty("balance_micro").GetInt64().ShouldBe(1_000);
        body.GetProperty("reserved_micro").GetInt64().ShouldBe(0);
        body.GetProperty("period_cap_micro").GetInt64().ShouldBe(9_000);
        body.GetProperty("period_spent_micro").GetInt64().ShouldBe(0);
        body.GetProperty("period_start").GetString().ShouldBe(await CurrentPeriodStartAsync(world));
        body.GetProperty("usage").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Member_Without_Usage_Read_Is_Forbidden()
    {
        await using var world = await StartAsync();
        await SeedAccountAsync(world, world.Org);

        var answer = await GetAsync(world, world.Org, user: world.Viewer);

        answer.Status.ShouldBe(HttpStatusCode.Forbidden);
        answer.ErrorCode.ShouldBe("forbidden");
    }

    [Fact]
    public async Task Foreign_Org_Answers_Like_A_Missing_One()
    {
        await using var world = await StartAsync();
        await SeedAccountAsync(world, world.Org);
        await SeedAccountAsync(world, world.OtherOrg);

        // The caller is a member of world.Org only, so the foreign org is not one of their memberships.
        var orgMember = await AddMemberAsync(_fixture, world.Database.Name, world.Org, "tenant_admin");
        var foreign = await world.Client.SendAsync(
            HttpMethod.Get, Url(world.OtherOrg), As(orgMember, world.Org));
        var missing = await world.Client.SendAsync(
            HttpMethod.Get, Url(Guid.CreateVersion7()), As(orgMember, world.Org));

        foreign.Status.ShouldBe(HttpStatusCode.Forbidden);
        missing.Status.ShouldBe(HttpStatusCode.Forbidden);
        foreign.ErrorCode.ShouldBe(missing.ErrorCode);
        foreign.ErrorCode.ShouldBe("forbidden");

        var serviceForeign = await world.Client.SendAsync(
            HttpMethod.Get,
            Url(world.Org),
            TenancyApiFactory.Resolved(
                serviceOrg: world.OtherOrg,
                serviceProject: world.OtherProject,
                servicePermissions: ["usage:read"]));
        var serviceMissing = await world.Client.SendAsync(
            HttpMethod.Get,
            Url(Guid.CreateVersion7()),
            TenancyApiFactory.Resolved(
                serviceOrg: world.OtherOrg,
                serviceProject: world.OtherProject,
                servicePermissions: ["usage:read"]));

        serviceForeign.Status.ShouldBe(HttpStatusCode.NotFound);
        serviceMissing.Status.ShouldBe(HttpStatusCode.NotFound);
        serviceForeign.ErrorCode.ShouldBe(serviceMissing.ErrorCode);
        serviceForeign.ErrorCode.ShouldBe("not_found");
    }

    [Fact]
    public async Task Another_Tenants_Account_And_Calls_Never_Appear()
    {
        await using var world = await StartAsync();
        await SeedAccountAsync(world, world.Org, balanceMicro: 111, reservedMicro: 11, periodCapMicro: 1_111);
        await SeedCallAsync(world, world.Org, world.Project, costMicro: 111);
        await SeedAccountAsync(world, world.OtherOrg, balanceMicro: 222, reservedMicro: 22, periodCapMicro: 2_222);
        await SeedCallAsync(world, world.OtherOrg, world.OtherProject, costMicro: 222);

        var own = await GetAsync(world, world.Org);
        own.Status.ShouldBe(HttpStatusCode.OK, own.ErrorMessage);
        own.Body.GetProperty("balance_micro").GetInt64().ShouldBe(111);
        own.Body.GetProperty("period_cap_micro").GetInt64().ShouldBe(1_111);
        var ownUsage = own.Body.GetProperty("usage").EnumerateArray().ShouldHaveSingleItem();
        ownUsage.GetProperty("project_id").GetGuid().ShouldBe(world.Project);
        ownUsage.GetProperty("cost_micro").GetInt64().ShouldBe(111);

        var other = await GetAsync(world, world.OtherOrg, user: world.OtherAdmin);
        other.Status.ShouldBe(HttpStatusCode.OK, other.ErrorMessage);
        other.Body.GetProperty("balance_micro").GetInt64().ShouldBe(222);
        other.Body.GetProperty("period_cap_micro").GetInt64().ShouldBe(2_222);
        var otherUsage = other.Body.GetProperty("usage").EnumerateArray().ShouldHaveSingleItem();
        otherUsage.GetProperty("project_id").GetGuid().ShouldBe(world.OtherProject);
        otherUsage.GetProperty("cost_micro").GetInt64().ShouldBe(222);
    }
}
