using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AgentPoolTests
{
    [Fact]
    public async Task ARepeatedTopLevelMember_IsRefused_AndChangesNothing()
    {
        await using var world = await StartAsync();
        var dupeKey = CreateBody("dupe").Replace("\"pool_key\":\"dupe\"", "\"pool_key\":\"dupe\",\"pool_key\":\"other\"", StringComparison.Ordinal);
        RoleProfileCalls.ShouldRefuse(await CreateAsync(world, dupeKey), string.Empty, "invalid_json");
        (await PoolCountAsync(world)).ShouldBe(0);
        var created = await CreateAsync(world, CreateBody("kept"));
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var url = world.Pool(created.Id());
        var dupeState = await PatchAsync(world, url, """{"state":"disabled","state":"active"}""", "\"1\"");
        RoleProfileCalls.ShouldRefuse(dupeState, string.Empty, "invalid_json");
        var read = await GetAsync(world, url);
        read.ETag.ShouldBe("\"1\"");
        read.Text("state").ShouldBe("active");
    }

    [Fact]
    public async Task ARepeatedModeInsideCapability_IsNotStoredAsIngestOnly()
    {
        await using var world = await StartAsync();
        var body = CreateBody("dupe-mode").Replace("\"mode\":\"full\"", "\"mode\":\"full\",\"mode\":\"ingest_only\"", StringComparison.Ordinal);
        var answer = await CreateAsync(world, body);
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("capability_invalid");
        (await PoolCountAsync(world)).ShouldBe(0);
    }

    [Theory]
    [InlineData("\\u0000")]
    [InlineData("\\ud800")]
    public async Task AnUnstorableCapabilityString_IsRefused_NotA500(string escape)
    {
        await using var world = await StartAsync();
        var body = CreateBody("unstorable").Replace("playwright", "play" + escape + "wright", StringComparison.Ordinal);
        var answer = await CreateAsync(world, body);
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("capability_invalid");
        (await PoolCountAsync(world)).ShouldBe(0);
    }

    [Theory]
    [InlineData("limit=0", "limit", "out_of_range")]
    [InlineData("limit=-1", "limit", "out_of_range")]
    [InlineData("limit=abc", "limit", "out_of_range")]
    [InlineData("limit=201", "limit", "out_of_range")]
    [InlineData("cursor=abc", "cursor", "malformed")]
    [InlineData("cursor=not-a-cursor", "cursor", "malformed")]
    public async Task ABadListQuery_Is422(string query, string path, string reason)
    {
        await using var world = await StartAsync();
        var answer = await GetAsync(world, $"{world.Pools}?{query}");
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("request_invalid");
        RoleProfileCalls.Details(answer).ShouldContain(detail => detail.Path == path && detail.Reason == reason);
    }

    [Fact]
    public async Task AReusedIdempotencyKeyWithADifferentBody_Is409_AndWritesOneRow()
    {
        await using var world = await StartAsync();
        var key = NewKey();
        var first = await CreateAsync(world, CreateBody("nightly"), key);
        var conflict = await CreateAsync(world, CreateBody("nightly", cap: 4), key);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        conflict.Status.ShouldBe(HttpStatusCode.Conflict, conflict.ErrorMessage);
        conflict.ErrorCode.ShouldBe("idempotency_conflict");
        (await PoolCountAsync(world)).ShouldBe(1);
        (await AuditCountAsync(world, "agent_pool.create")).ShouldBe(1);
    }

    [Fact]
    public async Task ADisabledPool_CountsTowardTheFiftyCap()
    {
        await using var world = await StartAsync();
        var parked = await CreateAsync(world, CreateBody("parked"));
        parked.Status.ShouldBe(HttpStatusCode.Created, parked.ErrorMessage);
        (await PatchAsync(world, world.Pool(parked.Id()), """{"state":"disabled"}""", "\"1\"")).Status.ShouldBe(HttpStatusCode.OK);
        await _fixture.ExecuteAsync(world.Database, $"""
            insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability)
            select gen_random_uuid(), '{world.Org:D}', 'seeded-' || n, 1, jsonb_build_object() from generate_series(1, 48) as n
            """);
        (await CreateAsync(world, CreateBody("last"))).Status.ShouldBe(HttpStatusCode.Created);
        var over = await CreateAsync(world, CreateBody("over"));
        RoleProfileCalls.ShouldRefuse(over, "/pool_key", "too_many_pools");
        (await PoolCountAsync(world)).ShouldBe(50);
    }

    [Fact]
    public async Task ALaterRepeatedSupportsBlockWithABadValue_IsRefused_NotA500()
    {
        await using var world = await StartAsync();
        const string second = ""","supports":{"discovery":true,"step_events":true,"retry":true,"cancel":"x"}}}""";
        var body = CreateBody("dupe-supports")[..^2] + second;
        var answer = await CreateAsync(world, body);
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("capability_invalid");
        (await PoolCountAsync(world)).ShouldBe(0);
    }
}
