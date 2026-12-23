// The organization's magic-link switch through the real host and a migrated PostgreSQL:
// `GET /v1/orgs/{o}` and `PATCH /v1/orgs/{o}` carry `magic_link_enabled` under
// `organization:write`, `If-Match`, the antiforgery token for a cookie session, and audit,
// and another organization never sees or changes it.
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The organization's e-mailed magic-link sign-in switch: default true, round-trips false,
/// requires <c>organization:write</c>, <c>If-Match</c> and the antiforgery token on a cookie
/// session, audits the field name without its value, and stays inside one organization.
/// </summary>
[Trait("Category", "Docker")]
public sealed class OrgMagicLinkSettingsTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public OrgMagicLinkSettingsTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    /// <summary>The switch starts true, false round-trips through GET, and the audit names the field only.</summary>
    [Fact]
    public async Task Patch_DefaultTrue_FalseRoundTrips_AndAuditNamesOnlyTheField()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);
        using var client = api.CreateClient();
        var founder = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, founder, Unique.Slug("magic-link"));
        var caller = TenancyApiFactory.Resolved(user: founder);

        var read = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{org}", caller);
        read.Status.ShouldBe(HttpStatusCode.OK);
        read.Body.GetProperty("magic_link_enabled").GetBoolean().ShouldBeTrue();

        var patched = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            caller,
            new { magic_link_enabled = false },
            NewKey(),
            read.ETag);
        patched.Status.ShouldBe(HttpStatusCode.OK);
        patched.Body.GetProperty("magic_link_enabled").GetBoolean().ShouldBeFalse();

        var reread = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{org}", caller);
        reread.Status.ShouldBe(HttpStatusCode.OK);
        reread.Body.GetProperty("magic_link_enabled").GetBoolean().ShouldBeFalse();

        (await _fixture.ScalarAsync<string>(
            database,
            $"select metadata::text from public.audit_log where org_id = '{org}' and action = 'organization.update'"))
            .ShouldBe("""{"fields": "magic_link_enabled"}""");
        (await _fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.audit_log where org_id = '{org}' and action = 'organization.update' "
            + "and metadata::text ilike '%false%'"))
            .ShouldBe(0, "the audit row names the changed field, never its value");
    }

    /// <summary>A body that omits the switch leaves the stored value unchanged.</summary>
    [Fact]
    public async Task Patch_OmittedSwitch_LeavesTheStoredValue()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);
        using var client = api.CreateClient();
        var founder = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, founder, Unique.Slug("magic-link-omit"));
        var caller = TenancyApiFactory.Resolved(user: founder);

        var read = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{org}", caller);
        var off = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            caller,
            new { magic_link_enabled = false },
            NewKey(),
            read.ETag);
        off.Status.ShouldBe(HttpStatusCode.OK);

        var renamed = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            caller,
            new { name = "Renamed" },
            NewKey(),
            off.ETag);
        renamed.Status.ShouldBe(HttpStatusCode.OK);
        renamed.Body.GetProperty("magic_link_enabled").GetBoolean().ShouldBeFalse();
        renamed.Body.GetProperty("name").GetString().ShouldBe("Renamed");
    }

    /// <summary>A member without <c>organization:write</c> is refused and nothing is written.</summary>
    [Fact]
    public async Task Patch_RequiresOrganizationWrite()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);
        using var client = api.CreateClient();
        var founder = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, founder, Unique.Slug("magic-link-denied"));
        var bare = await AddMemberAsync(_fixture, database, org, roleCode: null);

        var read = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{org}", TenancyApiFactory.Resolved(user: founder));
        var denied = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            TenancyApiFactory.Resolved(user: bare),
            new { magic_link_enabled = false },
            NewKey(),
            read.ETag);

        denied.Status.ShouldBe(HttpStatusCode.Forbidden);
        denied.ErrorCode.ShouldBe("forbidden");
        (await _fixture.ScalarAsync<bool>(
            database,
            $"select magic_link_enabled from public.organization where id = '{org}'"))
            .ShouldBeTrue();
    }

    /// <summary>A missing or stale <c>If-Match</c> refuses the write and leaves the switch unchanged.</summary>
    [Fact]
    public async Task Patch_RequiresCurrentIfMatch()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);
        using var client = api.CreateClient();
        var founder = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, founder, Unique.Slug("magic-link-etag"));
        var caller = TenancyApiFactory.Resolved(user: founder);

        var read = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{org}", caller);
        var missing = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            caller,
            new { magic_link_enabled = false },
            NewKey());
        missing.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var stale = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{org}",
            caller,
            new { magic_link_enabled = false },
            NewKey(),
            ifMatch: "\"999\"");
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        stale.ErrorCode.ShouldBe("precondition_failed");

        (await _fixture.ScalarAsync<bool>(
            database,
            $"select magic_link_enabled from public.organization where id = '{org}'"))
            .ShouldBeTrue("a refused precondition writes nothing");
        (await _fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.audit_log where org_id = '{org}' and action = 'organization.update'"))
            .ShouldBe(0, "a refused write appends no audit row");
        read.ETag.ShouldNotBeNull();
    }

    /// <summary>A cookie session must send the antiforgery pair to PATCH the switch; without it nothing changes.</summary>
    [Fact]
    public async Task Patch_CookieSession_NeedsTheAntiforgeryToken()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var (org, _) = await CookieSessionHost.SeedTenantAsync(_fixture, database);
        await using var host = CookieSessionHost.Start(_fixture.AppConnectionString(database));
        using var client = host.CreateSessionClient();
        var pair = await host.SignInAsync(client);

        using var read = await SendAsCookieAsync(client, HttpMethod.Get, $"/v1/orgs/{org:D}", pair.Both(), org, null, null, null);
        read.StatusCode.ShouldBe(HttpStatusCode.OK, await read.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var etag = read.Headers.ETag?.Tag;
        etag.ShouldNotBeNullOrWhiteSpace();

        using var refused = await SendAsCookieAsync(
            client,
            HttpMethod.Patch,
            $"/v1/orgs/{org:D}",
            pair.Both(),
            org,
            etag,
            null,
            """{"magic_link_enabled":false}""");
        var refusal = await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, refusal);
        using (var document = JsonDocument.Parse(refusal))
        {
            document.RootElement.GetProperty("error").GetProperty("code").GetString().ShouldBe("csrf_failed");
        }

        (await _fixture.ScalarAsync<bool>(
            database,
            $"select magic_link_enabled from public.organization where id = '{org:D}'"))
            .ShouldBeTrue("a refused CSRF request writes nothing");

        using var accepted = await SendAsCookieAsync(
            client,
            HttpMethod.Patch,
            $"/v1/orgs/{org:D}",
            pair.Both(),
            org,
            etag,
            pair.Xsrf,
            """{"magic_link_enabled":false}""");
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        (await _fixture.ScalarAsync<bool>(
            database,
            $"select magic_link_enabled from public.organization where id = '{org:D}'"))
            .ShouldBeFalse();
    }

    /// <summary>Another organization never sees or changes the switch, and its own stays separate.</summary>
    [Fact]
    public async Task Patch_AnotherOrgNeverSeesOrChangesTheSwitch()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = _hosts.RealResolver(database);
        using var client = api.CreateClient();
        var founderA = Guid.CreateVersion7();
        var founderB = Guid.CreateVersion7();
        var orgA = await CreateOrgAsync(client, founderA, Unique.Slug("magic-link-a"));
        var orgB = await CreateOrgAsync(client, founderB, Unique.Slug("magic-link-b"));
        var callerA = TenancyApiFactory.Resolved(user: founderA);
        var callerB = TenancyApiFactory.Resolved(user: founderB);

        var readA = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{orgA}", callerA);
        var setA = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/orgs/{orgA}",
            callerA,
            new { magic_link_enabled = false },
            NewKey(),
            readA.ETag);
        setA.Status.ShouldBe(HttpStatusCode.OK);

        // A non-member is refused before any tenant opens, and the answer carries nothing of org A.
        var foreign = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{orgA}", callerB);
        foreign.Status.ShouldBe(HttpStatusCode.Forbidden);
        foreign.Body.GetRawText().ShouldNotContain("magic_link_enabled");
        (await client.SendAsync(
                HttpMethod.Patch,
                $"/v1/orgs/{orgA}",
                callerB,
                new { magic_link_enabled = true },
                NewKey(),
                setA.ETag))
            .Status.ShouldBe(HttpStatusCode.Forbidden);

        var readB = await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{orgB}", callerB);
        readB.Status.ShouldBe(HttpStatusCode.OK);
        readB.Body.GetProperty("magic_link_enabled").GetBoolean().ShouldBeTrue();

        (await client.SendAsync(
                HttpMethod.Patch,
                $"/v1/orgs/{orgB}",
                callerB,
                new { magic_link_enabled = false },
                NewKey(),
                readB.ETag))
            .Status.ShouldBe(HttpStatusCode.OK);

        (await client.SendAsync(HttpMethod.Get, $"/v1/orgs/{orgA}", callerA))
            .Body.GetProperty("magic_link_enabled").GetBoolean()
            .ShouldBeFalse("org B's write never reaches org A");
    }

    /// <summary>One browser request for the org route: cookies, the org header, If-Match and optional XSRF token.</summary>
    private static async Task<HttpResponseMessage> SendAsCookieAsync(
        HttpClient client,
        HttpMethod method,
        string url,
        string cookies,
        Guid org,
        string? ifMatch,
        string? xsrf,
        string? json)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Cookie", cookies);
        request.Headers.Add("X-Evidgate-Org", org.ToString("D"));
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (xsrf is not null)
        {
            request.Headers.Add(CookieSessionHost.XsrfHeader, xsrf);
        }

        if (json is not null)
        {
            request.Headers.Add("Idempotency-Key", NewKey());
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }
}
