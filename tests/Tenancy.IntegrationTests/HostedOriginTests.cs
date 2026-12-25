using System.Net;
using System.Net.Http.Headers;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The hosted-origin routes through the real host and a real PostgreSQL: add, list, remove, idempotent replay,
/// duplicates, validation refusals and foreign ids. Permissions, tokens and the limit race are in
/// <c>HostedOriginTests.Safety.cs</c>.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class HostedOriginTests
{
    private readonly PostgresTenancyFixture _fixture;

    public HostedOriginTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task AnOrigin_IsAddedListedRemovedAndNotListedAgain_WithAuditRows()
    {
        await using var world = await StartAsync();

        var first = await AddAsync(world, "https://staging.example.com:8443");
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        first.Text("origin").ShouldBe("https://staging.example.com:8443");
        first.Text("created_at").ShouldNotBeNullOrEmpty();
        var firstId = first.Id();

        var second = await AddAsync(world, "https://bücher.example.com");
        second.Status.ShouldBe(HttpStatusCode.Created, second.ErrorMessage);
        second.Text("origin").ShouldBe("https://xn--bcher-kva.example.com");
        var secondId = second.Id();

        var third = await AddAsync(world, "https://api.example.com:443");
        third.Status.ShouldBe(HttpStatusCode.Created, third.ErrorMessage);
        third.Text("origin").ShouldBe("https://api.example.com");
        var thirdId = third.Id();

        var listed = await ListAsync(world);
        listed.Status.ShouldBe(HttpStatusCode.OK, listed.ErrorMessage);
        Ids(listed).ShouldBe([firstId, secondId, thirdId]);

        (await RemoveAsync(world, secondId)).Status.ShouldBe(HttpStatusCode.NoContent);
        var repeated = await RemoveAsync(world, secondId);
        repeated.Status.ShouldBe(HttpStatusCode.NotFound);
        repeated.ErrorCode.ShouldBe("not_found");

        Ids(await ListAsync(world)).ShouldBe([firstId, thirdId]);
        (await RemovedAtAsync(world, secondId)).ShouldNotBeNull();
        (await LiveCountAsync(world)).ShouldBe(2);
        (await AuditCountAsync(world, "hosted_origin.add")).ShouldBe(3);
        (await AuditCountAsync(world, "hosted_origin.remove")).ShouldBe(1);
        (await AuditCountAsync(world, "hosted_origin.remove", secondId)).ShouldBe(1);
        (await AuditCountAsync(world, "hosted_origin.add", firstId)).ShouldBe(1);

        // A removed site is free to declare again; the live row is the new one, not the removed row.
        var readded = await AddAsync(world, "https://bücher.example.com");
        readded.Status.ShouldBe(HttpStatusCode.Created, readded.ErrorMessage);
        readded.Id().ShouldNotBe(secondId);
        (await AuditCountAsync(world, "hosted_origin.add")).ShouldBe(4);
    }

    [Fact]
    public async Task ASignedAdd_ReplaysTheSameOrigin_AndADuplicateOrADifferentBodyConflicts()
    {
        await using var world = await StartAsync();
        var key = NewKey();

        var first = await AddAsync(world, "https://staging.example.com", key);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var replay = await AddAsync(world, "https://staging.example.com", key);
        replay.Status.ShouldBe(HttpStatusCode.Created, replay.ErrorMessage);
        replay.Id().ShouldBe(first.Id());
        (await LiveCountAsync(world)).ShouldBe(1);
        (await AuditCountAsync(world, "hosted_origin.add")).ShouldBe(1);

        // Default and explicit 443 are the same live site.
        var duplicate = await AddAsync(world, "https://staging.example.com:443");
        duplicate.Status.ShouldBe(HttpStatusCode.Conflict);
        duplicate.ErrorCode.ShouldBe("hosted_origin_duplicate");

        var reusedKey = await AddAsync(world, "https://other.example.com", key);
        reusedKey.Status.ShouldBe(HttpStatusCode.Conflict);

        var otherPort = await AddAsync(world, "https://staging.example.com:8443");
        otherPort.Status.ShouldBe(HttpStatusCode.Created, otherPort.ErrorMessage);
        (await LiveCountAsync(world)).ShouldBe(2);
    }

    [Fact]
    public async Task InvalidOrigins_Are422HostedOriginInvalid_WithAReason_AndNothingIsStored()
    {
        await using var world = await StartAsync();
        var cases = new (string Origin, string Reason)[]
        {
            ("http://staging.example.com", "scheme_not_https"),
            ("https://staging.example.com/", "path"),
            ("https://user@staging.example.com", "user_info"),
            ("https://*.example.com", "wildcard"),
            ("https://127.0.0.1", "address_literal"),
            ("https://0x7f.1", "address_literal"),
            ("https://127.1", "address_literal"),
            ("https://[::1]", "address_literal"),
            ("https://::1", "address_literal"),
            ("https://localhost", "blocked_name"),
            ("https://staging.local", "blocked_name"),
            ("https://db.internal", "blocked_name"),
            ("https://intranet", "blocked_name"),
            ("https://staging.example.com.", "trailing_dot"),
            ("https://staging.example.com:0", "port_invalid"),
            ("https://staging.example.com:", "port_empty"),
            ("https://ｌｏｃａｌｈｏｓｔ", "blocked_name"),
            ("https://１２７。０。０。１", "address_literal"),
        };

        foreach (var (origin, reason) in cases)
        {
            var answer = await AddAsync(world, origin);

            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, $"{origin}: {answer.ErrorMessage}");
            answer.ErrorCode.ShouldBe("hosted_origin_invalid", origin);
            var detail = answer.Body.GetProperty("error").GetProperty("details")[0];
            detail.GetProperty("path").GetString().ShouldBe("/origin", origin);
            detail.GetProperty("reason").GetString().ShouldBe(reason, origin);
        }

        (await LiveCountAsync(world)).ShouldBe(0);
        foreach (var raw in new[] { "{}", """{"origin":"https://ok.example.com","extra":1}""", "{" })
        {
            var refused = await world.Client.SendRawAsync(HttpMethod.Post, world.Origins, world.Admin, raw, NewKey());

            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, raw);
            refused.ErrorCode.ShouldBe("hosted_origin_invalid", raw);
        }

        var oversized = await AddAsync(world, "https://" + new string('a', 2100) + ".example.com");
        oversized.Status.ShouldBe(HttpStatusCode.RequestEntityTooLarge);

        var valid = await AddAsync(world, "https://staging.example.com");
        valid.Status.ShouldBe(HttpStatusCode.Created, valid.ErrorMessage);
    }

    [Fact]
    public async Task ForeignProjectAndTenantIds_Are404_AndAnotherProjectsOriginIdIs404()
    {
        await using var world = await StartAsync();
        var own = await AddAsync(world, "https://own.example.com");
        own.Status.ShouldBe(HttpStatusCode.Created, own.ErrorMessage);
        var ownId = own.Id();

        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("origins-sibling"));
        var siblingAdd = await AddAsync(world, "https://sibling.example.com", project: sibling);
        siblingAdd.Status.ShouldBe(HttpStatusCode.Created, siblingAdd.ErrorMessage);
        var siblingId = siblingAdd.Id();

        Ids(await ListAsync(world, project: sibling)).ShouldBe([siblingId]);
        (await RemoveAsync(world, siblingId)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await RemoveAsync(world, ownId, project: sibling)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await LiveCountAsync(world)).ShouldBe(1);
        (await LiveCountAsync(world, sibling)).ShouldBe(1);

        Guid otherOrg;
        Guid otherProject;
        Guid otherOriginId;
        using (var other = world.Api.CreateClient())
        {
            var otherUser = Guid.CreateVersion7();
            otherOrg = await CreateOrgAsync(other, otherUser, Unique.Slug("origins-other"));
            otherProject = await CreateProjectAsync(other, otherUser, otherOrg, Unique.Slug("origins-other-project"));
            var created = await AddAsync(world, "https://other.example.com", project: otherProject,
                caller: TenancyApiFactory.Resolved(user: otherUser, orgHeader: otherOrg));
            created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
            otherOriginId = created.Id();
        }

        var foreignList = await ListAsync(world, project: otherProject);
        var foreignAdd = await AddAsync(world, "https://foreign.example.com", project: otherProject);
        var foreignRemove = await RemoveAsync(world, otherOriginId);
        var unknown = await ListAsync(world, project: Guid.CreateVersion7());

        foreach (var answer in new[] { foreignList, foreignAdd, foreignRemove, unknown })
        {
            answer.Status.ShouldBe(HttpStatusCode.NotFound, answer.ErrorMessage);
            answer.ErrorCode.ShouldBe("not_found");
        }

        (await LiveCountAsync(world, project: otherProject, org: otherOrg)).ShouldBe(1);
    }

    // ------------------------------------------------------------------ world and helpers

    private sealed record World(TenancyApiFactory Api, HttpClient Client, string Database, Guid User, Guid Org, Guid Project) : IAsyncDisposable
    {
        public Action<HttpRequestHeaders> Admin => TenancyApiFactory.Resolved(user: User, orgHeader: Org);

        public string Origins => $"/v1/projects/{Project}/hosted-origins";

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Api.DisposeAsync();
        }
    }

    private async Task<World> StartAsync()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var api = TenancyApiFactory.RealResolver(_fixture.AppConnectionString(database));
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("origins"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("origins-project"));

        return new World(api, client, database, user, org, project);
    }

    private static string OriginsUrl(World world, Guid? project = null) =>
        $"/v1/projects/{project ?? world.Project}/hosted-origins";

    private static Task<ApiAnswer> ListAsync(World world, Action<HttpRequestHeaders>? caller = null, Guid? project = null) =>
        world.Client.SendAsync(HttpMethod.Get, OriginsUrl(world, project), caller ?? world.Admin);

    private static Task<ApiAnswer> AddAsync(
        World world,
        string origin,
        string? idempotencyKey = null,
        Action<HttpRequestHeaders>? caller = null,
        Guid? project = null) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            OriginsUrl(world, project),
            caller ?? world.Admin,
            new { origin },
            idempotencyKey ?? NewKey());

    private static Task<ApiAnswer> RemoveAsync(World world, Guid originId, Action<HttpRequestHeaders>? caller = null, Guid? project = null) =>
        world.Client.SendAsync(
            HttpMethod.Delete,
            $"{OriginsUrl(world, project)}/{originId:D}",
            caller ?? world.Admin);

    private static IReadOnlyList<Guid> Ids(ApiAnswer page) =>
        [.. page.Body.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())];

    private Task<long> LiveCountAsync(World world, Guid? project = null, Guid? org = null) =>
        _fixture.ScalarAsync<long>(
            world.Database,
            $"""
            select count(*)
              from public.hosted_egress_origin
             where org_id = '{org ?? world.Org:D}' and project_id = '{project ?? world.Project:D}' and removed_at is null
            """);

    private Task<string?> RemovedAtAsync(World world, Guid originId) =>
        _fixture.ScalarAsync<string?>(
            world.Database,
            $"select removed_at::text from public.hosted_egress_origin where org_id = '{world.Org:D}' and id = '{originId:D}'");

    private Task<long> AuditCountAsync(World world, string action, Guid? objectId = null) =>
        _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = '{action}'"
            + (objectId is null ? string.Empty : $" and object_id = '{objectId:D}'"));
}
