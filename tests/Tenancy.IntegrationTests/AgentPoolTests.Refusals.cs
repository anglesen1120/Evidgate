using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>What the pool routes refuse, and that a refused request leaves no row and changes none.</summary>
public sealed partial class AgentPoolTests
{
    [Theory]
    [InlineData("missing_member", "capability_invalid")]
    [InlineData("unknown_member", "capability_invalid")]
    [InlineData("oversized", "capability_invalid")]
    [InlineData("wrong_type", "capability_invalid")]
    [InlineData("not_an_object", "capability_invalid")]
    [InlineData("ingest_only", "capability_invalid")]
    [InlineData("unknown_major", "unsupported_protocol_major")]
    public async Task AnInvalidCapability_IsRefusedOnCreateAndOnChange(string shape, string code)
    {
        await using var world = await StartAsync();
        var existing = await CreateAsync(world, CreateBody("kept"));
        existing.Status.ShouldBe(HttpStatusCode.Created, existing.ErrorMessage);
        var bad = InvalidCapability(shape);

        var created = await CreateAsync(world, CreateBody("refused", capability: bad));
        var changed = await PatchAsync(
            world, world.Pool(existing.Id()), new JsonObject { ["capability"] = bad.DeepClone() }.ToJsonString(), "\"1\"");

        foreach (var answer in new[] { created, changed })
        {
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
            answer.ErrorCode.ShouldBe(code);
            RoleProfileCalls.Details(answer).ShouldAllBe(detail => detail.Path!.StartsWith("/capability", StringComparison.Ordinal));
        }

        (await PoolCountAsync(world)).ShouldBe(1);
        (await GetAsync(world, world.Pool(existing.Id()))).ETag.ShouldBe("\"1\"");
    }

    [Theory]
    [InlineData("""{"concurrency_cap":1,"capability":{}}""", "/pool_key", "required")]
    [InlineData("""{"pool_key":"Nightly","concurrency_cap":1}""", "/pool_key", "invalid_value")]
    [InlineData("""{"pool_key":"a_b","concurrency_cap":1}""", "/pool_key", "invalid_value")]
    [InlineData("""{"pool_key":"","concurrency_cap":1}""", "/pool_key", "invalid_value")]
    [InlineData("""{"pool_key":"a\n","concurrency_cap":1}""", "/pool_key", "invalid_value")]
    [InlineData("""{"pool_key":"\ud800","concurrency_cap":1}""", "/pool_key", "invalid_value")]
    [InlineData("""{"pool_key":"a\u0000","concurrency_cap":1}""", "/pool_key", "invalid_value")]
    [InlineData("""{"pool_key":"a"}""", "/concurrency_cap", "required")]
    [InlineData("""{"pool_key":"a","concurrency_cap":0}""", "/concurrency_cap", "invalid_value")]
    [InlineData("""{"pool_key":"a","concurrency_cap":101}""", "/concurrency_cap", "invalid_value")]
    [InlineData("""{"pool_key":"a","concurrency_cap":1.5}""", "/concurrency_cap", "invalid_value")]
    [InlineData("""{"pool_key":"a","concurrency_cap":"1"}""", "/concurrency_cap", "invalid_value")]
    [InlineData("""{"pool_key":"a","concurrency_cap":1}""", "/capability", "required")]
    public async Task ABadCreateBody_Is422_WithTheMemberNamed(string body, string path, string reason)
    {
        await using var world = await StartAsync();

        var answer = await CreateAsync(world, body);

        answer.ErrorCode.ShouldBe("request_invalid", answer.ErrorMessage);
        RoleProfileCalls.ShouldRefuse(answer, path, reason);
        (await PoolCountAsync(world)).ShouldBe(0);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"pool_key":"other"}""")]
    [InlineData("""{"state":"deleted"}""")]
    [InlineData("""{"state":"\ud800"}""")]
    [InlineData("""{"project_id":"0195e0a0-0000-7000-8000-000000000000"}""")]
    [InlineData("""{"concurrency_cap":null}""")]
    [InlineData("""[]""")]
    public async Task ABadChangeBody_Is422_AndChangesNothing(string body)
    {
        await using var world = await StartAsync();
        var existing = await CreateAsync(world, CreateBody("kept"));

        var answer = await PatchAsync(world, world.Pool(existing.Id()), body, "\"1\"");

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("request_invalid");
        var read = await GetAsync(world, world.Pool(existing.Id()));
        read.ETag.ShouldBe("\"1\"");
        read.Text("pool_key").ShouldBe("kept");
    }

    [Fact]
    public async Task TheBounds_AreAccepted_AndNonJsonAndOversizedBodiesAreNot()
    {
        await using var world = await StartAsync();

        (await CreateAsync(world, CreateBody(new string('a', 64), cap: 1))).Status.ShouldBe(HttpStatusCode.Created);
        (await CreateAsync(world, CreateBody("b", cap: 100))).Status.ShouldBe(HttpStatusCode.Created);
        var tooLong = await CreateAsync(world, CreateBody(new string('a', 65)));
        RoleProfileCalls.ShouldRefuse(tooLong, "/pool_key", "invalid_value");
        (await CreateAsync(world, "{not json")).Status.ShouldBe(HttpStatusCode.BadRequest);
        var oversized = CreateBody("big", capability: Capability(document => document["supports"]![new string('z', 70_000)] = true));
        (await CreateAsync(world, oversized)).Status.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        (await PoolCountAsync(world)).ShouldBe(2);
    }

    [Fact]
    public async Task AStaleOrMissingIfMatch_ChangesNothing()
    {
        await using var world = await StartAsync();
        var existing = await CreateAsync(world, CreateBody("kept"));
        var url = world.Pool(existing.Id());
        (await PatchAsync(world, url, """{"concurrency_cap":4}""", "\"1\"")).Status.ShouldBe(HttpStatusCode.OK);

        var stale = await PatchAsync(world, url, """{"concurrency_cap":5}""", "\"1\"");
        var missing = await PatchAsync(world, url, """{"concurrency_cap":5}""", ifMatch: null);

        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        stale.ErrorCode.ShouldBe("precondition_failed");
        RoleProfileCalls.Details(stale).ShouldBe([("/If-Match", "stale"), ("/version", "2")]);
        RoleProfileCalls.ShouldRefuse(missing, "/If-Match", "required");
        var read = await GetAsync(world, url);
        read.Body.GetProperty("concurrency_cap").GetInt32().ShouldBe(4);
        read.ETag.ShouldBe("\"2\"");
        (await AuditCountAsync(world, "agent_pool.update")).ShouldBe(1);
    }

    [Theory]
    [InlineData("0e-100000")]
    [InlineData("0E-16383")]
    public async Task ACapabilityNumberWithAnExponent_IsRefused_NotStored(string minor)
    {
        await using var world = await StartAsync();
        var body = CreateBody("refused").Replace("\"minor\":0", $"\"minor\":{minor}", StringComparison.Ordinal);
        body.ShouldContain(minor);

        var answer = await CreateAsync(world, body);

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("capability_invalid");
        (await PoolCountAsync(world)).ShouldBe(0);
    }

    [Theory]
    [InlineData("\"1")]
    [InlineData("1\"")]
    [InlineData("\"\"1\"\"")]
    [InlineData("\"")]
    public async Task AnUnbalancedIfMatch_IsRefused_NotApplied(string ifMatch)
    {
        await using var world = await StartAsync();
        var existing = await CreateAsync(world, CreateBody("kept"));
        var url = world.Pool(existing.Id());

        var answer = await PatchAsync(world, url, """{"concurrency_cap":4}""", ifMatch);

        RoleProfileCalls.ShouldRefuse(answer, "/If-Match", "invalid");
        (await GetAsync(world, url)).ETag.ShouldBe("\"1\"");
    }

    [Theory]
    [InlineData("viewer", false)]
    [InlineData("test_maintainer", true)]
    public async Task ARoleWithoutWrite_CannotCreateOrChange(string role, bool reads)
    {
        await using var world = await StartAsync();
        var existing = await CreateAsync(world, CreateBody("kept"));
        var url = world.Pool(existing.Id());
        var member = await AddMemberAsync(_fixture, world.Database, world.Org, role);
        var caller = TenancyApiFactory.Resolved(user: member, orgHeader: world.Org);

        var created = await CreateAsync(world, CreateBody("other"), caller: caller);
        var changed = await PatchAsync(world, url, """{"state":"disabled"}""", "\"1\"", caller);
        var listed = await GetAsync(world, world.Pools, caller);
        var read = await GetAsync(world, url, caller);

        created.Status.ShouldBe(HttpStatusCode.Forbidden);
        changed.Status.ShouldBe(HttpStatusCode.Forbidden);
        var expected = reads ? HttpStatusCode.OK : HttpStatusCode.Forbidden;
        listed.Status.ShouldBe(expected);
        read.Status.ShouldBe(expected);
        (await PoolCountAsync(world)).ShouldBe(1);
        (await GetAsync(world, url)).ETag.ShouldBe("\"1\"");
    }

    [Fact]
    public async Task AnotherOrganizationsPool_Is404_AndItsRoutesAreClosed()
    {
        await using var world = await StartAsync();
        var existing = await CreateAsync(world, CreateBody("kept"));
        var stranger = Guid.CreateVersion7();
        var other = await CreateOrgAsync(world.Client, stranger, Unique.Slug("other"));
        var caller = TenancyApiFactory.Resolved(user: stranger, orgHeader: other);
        var underOwnOrg = $"/v1/orgs/{other}/agent-pools/{existing.Id()}";

        var read = await GetAsync(world, underOwnOrg, caller);
        var changed = await PatchAsync(world, underOwnOrg, """{"state":"disabled"}""", "\"1\"", caller);
        var listed = await GetAsync(world, $"/v1/orgs/{other}/agent-pools", caller);

        foreach (var answer in new[] { read, changed })
        {
            answer.Status.ShouldBe(HttpStatusCode.NotFound, answer.ErrorMessage);
            answer.ErrorCode.ShouldBe("not_found");
        }

        Keys(listed).ShouldBeEmpty();

        // Naming the owning org in the path is refused at tenant resolution, for every route.
        var asStranger = TenancyApiFactory.Resolved(user: stranger);
        ApiAnswer[] foreign =
        [
            await GetAsync(world, world.Pools, asStranger),
            await GetAsync(world, world.Pool(existing.Id()), asStranger),
            await CreateAsync(world, CreateBody("intruder"), caller: asStranger),
            await PatchAsync(world, world.Pool(existing.Id()), """{"state":"disabled"}""", "\"1\"", asStranger),
        ];
        foreach (var answer in foreign)
        {
            answer.Status.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);
        }

        (await PoolCountAsync(world)).ShouldBe(1);
        (await GetAsync(world, world.Pool(existing.Id()))).Text("state").ShouldBe("active");
    }

    [Fact]
    public async Task ACiTokenIsForbidden_AndAnIngestTokenIsNotACredential_OnEveryRoute()
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var api = TenancyApiFactory.Ci(_fixture.AppConnectionString(database));
        using var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("pool"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("checkout"));
        var world = new World(api, client, database, user, org);
        var existing = await CreateAsync(world, CreateBody("kept"));
        existing.Status.ShouldBe(HttpStatusCode.Created, existing.ErrorMessage);
        var minted = await client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{project}/ingest-tokens", world.Admin, new { name = "gitlab" });
        var ingest = minted.Text("secret")!;
        var exchanged = await client.SendAsync(HttpMethod.Post, "/v1/ci/token", _ => { }, new { ingest_token = ingest });
        var ci = exchanged.Text("token")!;

        foreach (var (bearer, status) in new[] { (ci, HttpStatusCode.Forbidden), (ingest, HttpStatusCode.Unauthorized) })
        {
            Action<HttpRequestHeaders> caller = headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            ApiAnswer[] answers =
            [
                await GetAsync(world, world.Pools, caller),
                await GetAsync(world, world.Pool(existing.Id()), caller),
                await CreateAsync(world, CreateBody("intruder"), caller: caller),
                await PatchAsync(world, world.Pool(existing.Id()), """{"state":"disabled"}""", "\"1\"", caller),
            ];
            foreach (var answer in answers)
            {
                answer.Status.ShouldBe(status, answer.ErrorMessage);
            }
        }

        (await PoolCountAsync(world)).ShouldBe(1);
    }

    private static JsonNode InvalidCapability(string shape) => shape switch
    {
        "missing_member" => Capability(document => document.Remove("mode")),
        "unknown_member" => Capability(document => document["extra"] = true),
        // Over the 16 KiB document cap but under the route's body cap, so the reader names it.
        "oversized" => Capability(document => document["supports"]![new string('z', 17_000)] = true),
        "wrong_type" => Capability(document => document["platforms"] = "linux"),
        "not_an_object" => JsonValue.Create("playwright"),
        "ingest_only" => Capability(document => document["mode"] = "ingest_only"),
        "unknown_major" => Capability(document => document["protocol"]!["major"] = 2),
        _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "a shape this test does not build"),
    };
}
