using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The organization's Entra tenant allow list through the real host, the real evaluator and a migrated
/// PostgreSQL: <c>GET /v1/orgs/{o}</c> and <c>PATCH /v1/orgs/{o}</c> accept <c>allowed_entra_tenant_ids</c>
/// under <c>organization:write</c>, <c>If-Match</c>, validation and audit, and another organization never
/// sees it.
/// </summary>
[Trait("Category", "Docker")]
public sealed class OrgEntraTenantSettingsTests : IClassFixture<TenancyHostPool>
{
    private const string TenantA = "11111111-1111-4111-8111-111111111111";
    private const string TenantB = "22222222-2222-4222-8222-222222222222";
    private const string PersonalTenant = "9188040d-6c67-4c5b-b112-36a304b66dad";
    private const string ZeroTenant = "00000000-0000-0000-0000-000000000000";

    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public OrgEntraTenantSettingsTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    /// <summary>PATCH stores the list de-duplicated in order, returns it on the read, and audits once.</summary>
    [Fact]
    public async Task Patch_StoresDedupesReturnsAndAudits()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);
        using var client = api.CreateClient();
        var founder = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, founder, Unique.Slug("tenants"));
        var caller = TenancyApiFactory.Resolved(user: founder);

        var read = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{org}", caller);
        read.Status.ShouldBe(HttpStatusCode.OK);
        read.Body.GetProperty("allowed_entra_tenant_ids").ValueKind.ShouldBe(JsonValueKind.Null);

        var patched = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            caller,
            new { allowed_entra_tenant_ids = new[] { TenantA, TenantB, TenantA } },
            NewKey(),
            read.ETag);

        patched.Status.ShouldBe(HttpStatusCode.OK);
        patched.Body.GetProperty("allowed_entra_tenant_ids").EnumerateArray()
            .Select(item => item.GetString()).ShouldBe([TenantA, TenantB]);

        (await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{org}", caller))
            .Body.GetProperty("allowed_entra_tenant_ids").EnumerateArray()
            .Select(item => item.GetString()).ShouldBe([TenantA, TenantB]);

        (await _fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.audit_log where org_id = '{org}' and action = 'organization.update'"))
            .ShouldBe(1);
        (await _fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.audit_log where org_id = '{org}' and action = 'organization.update' "
            + $"and metadata::text ilike '%{TenantA}%'"))
            .ShouldBe(0, "the tenant ids stay out of the audit metadata");
    }

    /// <summary>An omitted list keeps the stored value; an empty array clears it to an empty list (admits nobody).</summary>
    [Fact]
    public async Task Patch_NullKeepsEmptyClears()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);
        using var client = api.CreateClient();
        var founder = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, founder, Unique.Slug("tenants-clear"));
        var caller = TenancyApiFactory.Resolved(user: founder);

        var read = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{org}", caller);
        var seeded = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            caller,
            new { allowed_entra_tenant_ids = new[] { TenantA } },
            NewKey(),
            read.ETag);
        seeded.Status.ShouldBe(HttpStatusCode.OK);

        var kept = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            caller,
            new { name = "Renamed" },
            NewKey(),
            seeded.ETag);
        kept.Status.ShouldBe(HttpStatusCode.OK);
        kept.Body.GetProperty("allowed_entra_tenant_ids").EnumerateArray()
            .Select(item => item.GetString()).ShouldBe([TenantA]);

        var cleared = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            caller,
            new { allowed_entra_tenant_ids = Array.Empty<string>() },
            NewKey(),
            kept.ETag);
        cleared.Status.ShouldBe(HttpStatusCode.OK);
        cleared.Body.GetProperty("allowed_entra_tenant_ids").GetArrayLength().ShouldBe(0);

        (await _fixture.ScalarAsync<bool>(
            database,
            $"select allowed_entra_tenant_ids = '{{}}'::uuid[] from public.organization where id = '{org}'"))
            .ShouldBeTrue("an empty array clears the list rather than storing null");
    }

    /// <summary>A member without <c>organization:write</c> is refused and nothing is written.</summary>
    [Fact]
    public async Task Patch_RequiresOrganizationWrite()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);
        using var client = api.CreateClient();
        var founder = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, founder, Unique.Slug("tenants-denied"));
        var bare = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            database,
            $"""
            insert into public."user" (id, email) values ('{bare}', 'bare-{bare:N}@example.test');
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values (gen_random_uuid(), '{org}', '{bare}', 'bare-{bare:N}@example.test', 'active');
            """);

        var read = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{org}", TenancyApiFactory.Resolved(user: founder));
        var denied = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            TenancyApiFactory.Resolved(user: bare),
            new { allowed_entra_tenant_ids = new[] { TenantA } },
            NewKey(),
            read.ETag);

        denied.Status.ShouldBe(HttpStatusCode.Forbidden);
        denied.ErrorCode.ShouldBe("forbidden");
        (await _fixture.ScalarAsync<bool>(
            database,
            $"select allowed_entra_tenant_ids is null from public.organization where id = '{org}'"))
            .ShouldBeTrue();
    }

    /// <summary>A missing or stale <c>If-Match</c> refuses the write and leaves the list unchanged.</summary>
    [Fact]
    public async Task Patch_RequiresCurrentIfMatch()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);
        using var client = api.CreateClient();
        var founder = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, founder, Unique.Slug("tenants-etag"));
        var caller = TenancyApiFactory.Resolved(user: founder);

        var read = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{org}", caller);
        var missing = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            caller,
            new { allowed_entra_tenant_ids = new[] { TenantA } },
            NewKey());
        missing.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var stale = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            caller,
            new { allowed_entra_tenant_ids = new[] { TenantA } },
            NewKey(),
            ifMatch: "\"999\"");
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        stale.ErrorCode.ShouldBe("precondition_failed");

        (await _fixture.ScalarAsync<bool>(
            database,
            $"select allowed_entra_tenant_ids is null from public.organization where id = '{org}'"))
            .ShouldBeTrue("a refused precondition writes nothing");
        (await _fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.audit_log where org_id = '{org}' and action = 'organization.update'"))
            .ShouldBe(0, "a refused write appends no audit row");
        read.ETag.ShouldNotBeNull();
    }

    /// <summary>Hostile or reserved tenant values are 422 with a field path and nothing is written.</summary>
    [Fact]
    public async Task Patch_InvalidTenantList_Is422WithFieldPath()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);
        using var client = api.CreateClient();
        var founder = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, founder, Unique.Slug("tenants-invalid"));
        var caller = TenancyApiFactory.Resolved(user: founder);
        var read = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{org}", caller);

        var hostile = new string[][]
        {
            ["not-a-guid"],
            [ZeroTenant],
            [PersonalTenant],
            [$"{{{TenantA}}}"],
            [TenantA.Replace("-", string.Empty, StringComparison.Ordinal)],
            ["  " + TenantA],
            [.. Enumerable.Range(1, 17).Select(index => $"00000000-0000-4000-8000-{index:D12}")],
        };

        foreach (var tenants in hostile)
        {
            var refused = await client.SendAsync(
                HttpMethod.Patch,
                $"/v1/orgs/{org}",
                caller,
                new { allowed_entra_tenant_ids = tenants },
                NewKey(),
                read.ETag);

            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, string.Join(",", tenants));
            refused.ErrorCode.ShouldBe("request_invalid");
            Details(refused).ShouldContain(detail =>
                detail.GetProperty("path").GetString() != null
                && detail.GetProperty("path").GetString()!.Replace("_", string.Empty, StringComparison.Ordinal)
                    .Contains("entratenant", StringComparison.OrdinalIgnoreCase));
        }

        (await _fixture.ScalarAsync<bool>(
            database,
            $"select allowed_entra_tenant_ids is null from public.organization where id = '{org}'"))
            .ShouldBeTrue();
        (await _fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.audit_log where org_id = '{org}' and action = 'organization.update'"))
            .ShouldBe(0, "an invalid list appends no audit row");
    }

    /// <summary>The largest accepted list stores every value; one more is refused above.</summary>
    [Fact]
    public async Task Patch_SixteenTenants_IsAccepted()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);
        using var client = api.CreateClient();
        var founder = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, founder, Unique.Slug("tenants-max"));
        var caller = TenancyApiFactory.Resolved(user: founder);
        var read = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{org}", caller);
        var tenants = Enumerable.Range(1, 16)
            .Select(index => $"00000000-0000-4000-8000-{index:D12}")
            .ToArray();

        var patched = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            caller,
            new { allowed_entra_tenant_ids = tenants },
            NewKey(),
            read.ETag);

        patched.Status.ShouldBe(HttpStatusCode.OK);
        patched.Body.GetProperty("allowed_entra_tenant_ids").GetArrayLength().ShouldBe(16);
        (await _fixture.ScalarAsync<int>(
            database,
            $"select cardinality(allowed_entra_tenant_ids) from public.organization where id = '{org}'"))
            .ShouldBe(16);
    }

    /// <summary>Another organization never sees or changes the list, and its own stays separate.</summary>
    [Fact]
    public async Task Patch_AnotherOrgNeverSeesTheList()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);
        using var client = api.CreateClient();
        var founderA = Guid.CreateVersion7();
        var founderB = Guid.CreateVersion7();
        var orgA = await CreateOrgAsync(client, founderA, Unique.Slug("tenants-a"));
        var orgB = await CreateOrgAsync(client, founderB, Unique.Slug("tenants-b"));
        var callerA = TenancyApiFactory.Resolved(user: founderA);
        var callerB = TenancyApiFactory.Resolved(user: founderB);

        var readA = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{orgA}", callerA);
        var setA = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{orgA}",
            callerA,
            new { allowed_entra_tenant_ids = new[] { TenantA } },
            NewKey(),
            readA.ETag);
        setA.Status.ShouldBe(HttpStatusCode.OK);

        // A non-member is refused before any tenant opens, and the answer carries nothing of org A.
        var foreign = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{orgA}", callerB);
        foreign.Status.ShouldBe(HttpStatusCode.Forbidden);
        foreign.Body.GetRawText().ShouldNotContain(TenantA);
        (await client.SendAsync(
                HttpMethod.Patch,
                $"/v1/orgs/{orgA}",
                callerB,
                new { allowed_entra_tenant_ids = new[] { TenantB } },
                NewKey(),
                setA.ETag))
            .Status.ShouldBe(HttpStatusCode.Forbidden);

        var readB = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{orgB}", callerB);
        readB.Status.ShouldBe(HttpStatusCode.OK);
        readB.Body.GetProperty("allowed_entra_tenant_ids").ValueKind.ShouldBe(JsonValueKind.Null);

        (await client.SendAsync(
                HttpMethod.Patch,
                $"/v1/orgs/{orgB}",
                callerB,
                new { allowed_entra_tenant_ids = new[] { TenantB } },
                NewKey(),
                readB.ETag))
            .Status.ShouldBe(HttpStatusCode.OK);

        (await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{orgA}", callerA))
            .Body.GetProperty("allowed_entra_tenant_ids").EnumerateArray()
            .Select(item => item.GetString()).ShouldBe([TenantA], "org B's list never reaches org A");
    }

    private static JsonElement[] Details(ApiAnswer answer) =>
        [.. answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()];
}
