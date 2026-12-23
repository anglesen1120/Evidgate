using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The switch needs a real <c>organization:write</c> role holder (not only the founder), a member with only <c>organization:read</c> is refused and changes nothing, and a PATCH that
/// changes the switch beside another field audits every changed field name and never its value.
/// </summary>
[Trait("Category", "Docker")]
public sealed class OrgMagicLinkSwitchRoleTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public OrgMagicLinkSwitchRoleTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task Patch_Switch_WithName_AuditsBothFieldNamesAndNoValues()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);
        using var client = api.CreateClient();
        var founder = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, founder, Unique.Slug("magic-link-multi"));
        var caller = TenancyApiFactory.Resolved(user: founder);

        var read = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{org}", caller);
        read.Status.ShouldBe(HttpStatusCode.OK);

        var patched = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            caller,
            new { name = "Renamed", magic_link_enabled = false },
            NewKey(),
            read.ETag);
        patched.Status.ShouldBe(HttpStatusCode.OK);
        patched.Body.GetProperty("name").GetString().ShouldBe("Renamed");
        patched.Body.GetProperty("magic_link_enabled").GetBoolean().ShouldBeFalse();

        (await _fixture.ScalarAsync<string>(
            database,
            $"select metadata::text from public.audit_log where org_id = '{org}' and action = 'organization.update'"))
            .ShouldBe("""{"fields": "name,magic_link_enabled"}""");
        (await _fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.audit_log where org_id = '{org}' and action = 'organization.update' "
            + "and (metadata::text ilike '%true%' or metadata::text ilike '%false%')"))
            .ShouldBe(0L, "the audit row names changed fields, never their values");
    }

    [Fact]
    public async Task Patch_Switch_TenantAdminMayChange_ViewerIsRefusedAndValueStays()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);
        using var client = api.CreateClient();
        var founder = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, founder, Unique.Slug("magic-link-roles"));
        var admin = await AddMemberAsync(_fixture, database, org, "tenant_admin");
        var viewer = await AddMemberAsync(_fixture, database, org, "viewer");

        var read = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{org}", TenancyApiFactory.Resolved(user: founder));
        read.Status.ShouldBe(HttpStatusCode.OK);
        read.Body.GetProperty("magic_link_enabled").GetBoolean().ShouldBeTrue();

        var denied = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            TenancyApiFactory.Resolved(user: viewer),
            new { magic_link_enabled = false },
            NewKey(),
            read.ETag);
        denied.Status.ShouldBe(HttpStatusCode.Forbidden);
        denied.ErrorCode.ShouldBe("forbidden");
        (await _fixture.ScalarAsync<bool>(
            database,
            $"select magic_link_enabled from public.organization where id = '{org}'"))
            .ShouldBeTrue("a viewer refusal changes nothing");
        (await _fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.audit_log where org_id = '{org}' and action = 'organization.update'"))
            .ShouldBe(0L, "a viewer refusal appends no audit row");

        var changed = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            TenancyApiFactory.Resolved(user: admin),
            new { magic_link_enabled = false },
            NewKey(),
            read.ETag);
        changed.Status.ShouldBe(HttpStatusCode.OK);
        changed.Body.GetProperty("magic_link_enabled").GetBoolean().ShouldBeFalse();
        (await _fixture.ScalarAsync<bool>(
            database,
            $"select magic_link_enabled from public.organization where id = '{org}'"))
            .ShouldBeFalse();
        (await _fixture.ScalarAsync<string>(
            database,
            $"select metadata::text from public.audit_log where org_id = '{org}' and action = 'organization.update'"))
            .ShouldBe("""{"fields": "magic_link_enabled"}""");
    }
}
