using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Agent pools through the real host and a real PostgreSQL: create, list, read, change, disable and enable. The
/// refusals are in <c>AgentPoolTests.Refusals.cs</c>; the races, grants and leak checks in
/// <c>AgentPoolTests.Safety.cs</c>.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class AgentPoolTests
{
    private readonly PostgresTenancyFixture _fixture;

    public AgentPoolTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task APool_IsCreatedReadListedChangedDisabledAndEnabled_WithOneAuditRowEach()
    {
        await using var world = await StartAsync();
        var capability = Capability();

        var created = await CreateAsync(world, CreateBody("nightly", 3, capability));

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        created.ETag.ShouldBe("\"1\"");
        created.Text("pool_key").ShouldBe("nightly");
        created.Text("state").ShouldBe("active");
        created.Body.GetProperty("concurrency_cap").GetInt32().ShouldBe(3);
        ShouldCarry(created, capability);
        var url = world.Pool(created.Id());

        var read = await GetAsync(world, url);
        read.Status.ShouldBe(HttpStatusCode.OK, read.ErrorMessage);
        read.ETag.ShouldBe("\"1\"");
        ShouldCarry(read, capability);
        var listed = await GetAsync(world, world.Pools);
        Keys(listed).ShouldBe(["nightly"]);

        var changed = await PatchAsync(world, url, """{"concurrency_cap":7}""", "\"1\"");
        changed.Status.ShouldBe(HttpStatusCode.OK, changed.ErrorMessage);
        changed.ETag.ShouldBe("\"2\"");
        changed.Body.GetProperty("concurrency_cap").GetInt32().ShouldBe(7);
        ShouldCarry(changed, capability);

        var next = Capability(document => document["platforms"] = new JsonArray("windows"));
        var replaced = await PatchAsync(world, url, new JsonObject { ["capability"] = next.DeepClone() }.ToJsonString(), "\"2\"");
        replaced.Status.ShouldBe(HttpStatusCode.OK, replaced.ErrorMessage);
        ShouldCarry(replaced, next);

        var disabled = await PatchAsync(world, url, """{"state":"disabled"}""", "\"3\"");
        disabled.Text("state").ShouldBe("disabled", disabled.ErrorMessage);
        var enabled = await PatchAsync(world, url, """{"state":"active"}""", "W/\"4\"");
        enabled.Text("state").ShouldBe("active", enabled.ErrorMessage);
        enabled.ETag.ShouldBe("\"5\"");
        enabled.Text("pool_key").ShouldBe("nightly");

        (await AuditCountAsync(world, "agent_pool.create")).ShouldBe(1);
        (await AuditCountAsync(world, "agent_pool.update")).ShouldBe(4);
    }

    [Fact]
    public async Task ASecondCreateOfAKey_Is409_AndAReplayAnswersTheSamePool()
    {
        await using var world = await StartAsync();
        var key = NewKey();
        var body = CreateBody("nightly");

        var first = await CreateAsync(world, body, key);
        var replay = await CreateAsync(world, body, key);
        var second = await CreateAsync(world, body);

        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        replay.Status.ShouldBe(HttpStatusCode.Created, replay.ErrorMessage);
        replay.Id().ShouldBe(first.Id());
        second.Status.ShouldBe(HttpStatusCode.Conflict);
        second.ErrorCode.ShouldBe("agent_pool_exists");
        (await PoolCountAsync(world)).ShouldBe(1);
        (await AuditCountAsync(world, "agent_pool.create")).ShouldBe(1);
    }

    [Fact]
    public async Task TheList_IsPagedOldestFirst()
    {
        await using var world = await StartAsync();
        foreach (var key in new[] { "c", "a", "b" })
        {
            (await CreateAsync(world, CreateBody(key))).Status.ShouldBe(HttpStatusCode.Created);
        }

        var first = await GetAsync(world, world.Pools + "?limit=2");
        Keys(first).ShouldBe(["c", "a"]);
        var cursor = first.Text("next_cursor").ShouldNotBeNull();

        var second = await GetAsync(world, $"{world.Pools}?limit=2&cursor={Uri.EscapeDataString(cursor)}");
        Keys(second).ShouldBe(["b"]);
        second.Text("next_cursor").ShouldBeNull();
    }

    // ------------------------------------------------------------------ world and helpers

    private sealed record World(TenancyApiFactory Api, HttpClient Client, string Database, Guid User, Guid Org) : IAsyncDisposable
    {
        public Action<HttpRequestHeaders> Admin => TenancyApiFactory.Resolved(user: User, orgHeader: Org);

        public string Pools => $"/v1/orgs/{Org}/agent-pools";

        public string Pool(Guid id) => $"{Pools}/{id}";

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Api.DisposeAsync();
        }
    }

    private async Task<World> StartAsync(
        IReadOnlyDictionary<string, string?>? configuration = null,
        Action<IServiceCollection>? services = null)
    {
        var database = await _fixture.SharedDatabaseAsync();
        var api = TenancyApiFactory.RealResolver(_fixture.AppConnectionString(database), configuration, services);
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("pool"));

        return new World(api, client, database, user, org);
    }

    private static JsonObject Capability(Action<JsonObject>? change = null)
    {
        var document = new JsonObject
        {
            ["protocol"] = new JsonObject { ["major"] = 1, ["minor"] = 0 },
            ["engine"] = new JsonObject { ["family"] = "playwright", ["version"] = "1.55.0" },
            ["platforms"] = new JsonArray("linux"),
            ["supports"] = new JsonObject
            {
                ["discovery"] = true,
                ["step_events"] = true,
                ["retry"] = true,
                ["cancel"] = true,
            },
            ["mode"] = "full",
        };
        change?.Invoke(document);

        return document;
    }

    private static string CreateBody(string poolKey, int cap = 3, JsonNode? capability = null) => new JsonObject
    {
        ["pool_key"] = poolKey,
        ["concurrency_cap"] = cap,
        ["capability"] = capability?.DeepClone() ?? Capability(),
    }.ToJsonString();

    private static Task<ApiAnswer> CreateAsync(
        World world,
        string body,
        string? idempotencyKey = null,
        Action<HttpRequestHeaders>? caller = null) =>
        RoleProfileCalls.SendAsync(world.Client, caller ?? world.Admin, HttpMethod.Post, world.Pools, body, null, idempotencyKey);

    private static Task<ApiAnswer> PatchAsync(
        World world,
        string url,
        string body,
        string? ifMatch,
        Action<HttpRequestHeaders>? caller = null) =>
        RoleProfileCalls.SendAsync(world.Client, caller ?? world.Admin, HttpMethod.Patch, url, body, ifMatch);

    private static Task<ApiAnswer> GetAsync(World world, string url, Action<HttpRequestHeaders>? caller = null) =>
        RoleProfileCalls.SendAsync(world.Client, caller ?? world.Admin, HttpMethod.Get, url);

    private static IReadOnlyList<string?> Keys(ApiAnswer page) =>
        [.. page.Body.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("pool_key").GetString())];

    private static void ShouldCarry(ApiAnswer answer, JsonNode capability) =>
        JsonNode.DeepEquals(JsonNode.Parse(answer.Body.GetProperty("capability").GetRawText()), capability)
            .ShouldBeTrue(answer.Body.GetRawText());

    private Task<long> PoolCountAsync(World world) =>
        _fixture.ScalarAsync<long>(world.Database, $"select count(*) from public.agent_pool where org_id = '{world.Org:D}'");

    private Task<long> AuditCountAsync(World world, string action) =>
        _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.audit_log where action = '{action}' and org_id = '{world.Org:D}'");
}
