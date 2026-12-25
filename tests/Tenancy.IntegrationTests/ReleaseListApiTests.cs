// GET /v1/projects/{p}/releases through the real host and a real PostgreSQL: the keyset page newest first, the
// project and tenant boundary, the component count, and the cursor and limit refusals shared with the run list.
#pragma warning disable CA1861
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The release list route: every item's whole summary, the descending keyset without a gap or a repeat, the 404 of an
/// unknown, soft-deleted or foreign project, and the 422 of a malformed cursor or an out-of-range limit.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class ReleaseListApiTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ReleaseListApiTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) => (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task ListReleases_ReturnsNewestFirst_WithEverySummaryMember()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var older = await InsertReleaseAsync(world, "older-draft", At("2026-02-01T10:00:00Z"), activate: false);
        var newer = await InsertReleaseAsync(world, "newer-active", At("2026-02-01T11:00:00Z"), components: 2);

        var answer = await ListAsync(world, "limit=50");

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        Items(answer).Select(item => item.GetProperty("release_id").GetGuid()).ToArray().ShouldBe(new[] { newer, older });
        var first = Items(answer)[0];
        first.EnumerateObject().Select(member => member.Name).ShouldBe(
            ["release_id", "name", "state", "created_at", "component_count", "decision_status", "decision", "completeness"], ignoreOrder: true);
        first.GetProperty("name").GetString().ShouldBe("newer-active");
        first.GetProperty("state").GetString().ShouldBe("active");
        first.GetProperty("created_at").GetDateTimeOffset().ShouldBe(At("2026-02-01T11:00:00Z"));
        first.GetProperty("component_count").GetInt32().ShouldBe(2);
        first.GetProperty("decision_status").GetString().ShouldBe("pending");
        first.GetProperty("decision").ValueKind.ShouldBe(JsonValueKind.Null);
        first.GetProperty("completeness").ValueKind.ShouldBe(JsonValueKind.Null);
        Items(answer)[1].GetProperty("state").GetString().ShouldBe("draft");
        answer.Body.GetProperty("next_cursor").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task ListReleases_TiedCreatedAt_BreaksTheTieByIdDescending()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var at = At("2026-02-01T12:00:00Z");
        var first = await InsertReleaseAsync(world, "tie-a", at);
        var second = await InsertReleaseAsync(world, "tie-b", at);

        var answer = await ListAsync(world, "limit=50");

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var expected = new[] { first, second }.OrderByDescending(id => id.ToString("D"), StringComparer.Ordinal).ToArray();
        Items(answer).Select(item => item.GetProperty("release_id").GetGuid()).ToArray().ShouldBe(expected);
    }

    [Fact]
    public async Task ListReleases_Pages_NewestFirst_NoGapNoRepeat_WithInsertsBetweenPages()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var seeded = new List<Guid>();
        for (var index = 0; index < 5; index++)
        {
            seeded.Add(await InsertReleaseAsync(world, $"seed-{index}", At("2026-02-01T10:00:00Z").AddMinutes(index)));
        }

        var first = await ListAsync(world, "limit=2");
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        Items(first).Select(item => item.GetProperty("release_id").GetGuid()).ToArray().ShouldBe(new[] { seeded[4], seeded[3] });
        var cursor = Cursor(first).ShouldNotBeNull();

        // One release ahead of the cursor and one behind it: the ahead row belongs before page one and is never
        // served after the cursor; the behind row is served on a later page, with no repeat and no gap.
        var ahead = await InsertReleaseAsync(world, "inserted-ahead", At("2026-02-01T13:00:00Z"));
        var behind = await InsertReleaseAsync(world, "inserted-behind", At("2026-02-01T09:00:00Z"));

        var second = await ListAsync(world, $"limit=2&cursor={Escape(cursor)}");
        second.Status.ShouldBe(HttpStatusCode.OK, second.ErrorMessage);
        Items(second).Select(item => item.GetProperty("release_id").GetGuid()).ToArray().ShouldBe(new[] { seeded[2], seeded[1] });
        var last = await ListAsync(world, $"limit=2&cursor={Escape(Cursor(second).ShouldNotBeNull())}");
        last.Status.ShouldBe(HttpStatusCode.OK, last.ErrorMessage);
        Items(last).Select(item => item.GetProperty("release_id").GetGuid()).ToArray().ShouldBe(new[] { seeded[0], behind });
        Cursor(last).ShouldBeNull();

        var fresh = await ListAsync(world, "limit=10");
        fresh.Status.ShouldBe(HttpStatusCode.OK, fresh.ErrorMessage);
        var ids = Items(fresh).Select(item => item.GetProperty("release_id").GetGuid()).ToArray();
        ids[0].ShouldBe(ahead, "a fresh read starts with the release inserted ahead of the old cursor");
        ids.Length.ShouldBe(7);
        ids.Distinct().Count().ShouldBe(7);
    }

    [Fact]
    public async Task ListReleases_AnotherProjectsAndAnotherOrgsReleases_NeverAppear()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var mine = await InsertReleaseAsync(world, "mine", At("2026-02-01T10:00:00Z"));
        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, "other");
        var siblings = await InsertReleaseAsync(world, "siblings", At("2026-02-01T11:00:00Z"), components: 0, project: sibling);

        var otherUser = Guid.CreateVersion7();
        var otherOrg = await CreateOrgAsync(world.Client, otherUser, Unique.Slug("rival"));
        var foreignProject = await CreateProjectAsync(world.Client, otherUser, otherOrg, "foreign");
        var foreign = await InsertReleaseAsync(world, "foreign", At("2026-02-01T12:00:00Z"), components: 0, project: foreignProject, org: otherOrg);

        var mineAnswer = await ListAsync(world, "limit=50");
        mineAnswer.Status.ShouldBe(HttpStatusCode.OK, mineAnswer.ErrorMessage);
        Items(mineAnswer).Select(item => item.GetProperty("release_id").GetGuid()).ToArray().ShouldBe(new[] { mine });

        var siblingAnswer = await ListAsync(world, "limit=50", project: sibling);
        siblingAnswer.Status.ShouldBe(HttpStatusCode.OK, siblingAnswer.ErrorMessage);
        Items(siblingAnswer).Select(item => item.GetProperty("release_id").GetGuid()).ToArray().ShouldBe(new[] { siblings });
        Items(siblingAnswer).Select(item => item.GetProperty("release_id").GetGuid()).ShouldNotContain(foreign);
    }

    [Fact]
    public async Task ListReleases_UnknownSoftDeletedAndForeignProject_404Identical()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, "other");
        await InsertReleaseAsync(world, "deleted-holder", At("2026-02-01T10:00:00Z"), components: 0, project: sibling);
        var beforeDelete = await ListAsync(world, project: sibling);
        beforeDelete.Status.ShouldBe(HttpStatusCode.OK, beforeDelete.ErrorMessage);
        await _fixture.ExecuteAsync(world.Database, $"update public.project set status = 'deleted' where id = '{sibling:D}'");
        var otherUser = Guid.CreateVersion7();
        var otherOrg = await CreateOrgAsync(world.Client, otherUser, Unique.Slug("rival"));
        var foreignProject = await CreateProjectAsync(world.Client, otherUser, otherOrg, "foreign");
        await InsertReleaseAsync(world, "foreign-holder", At("2026-02-01T10:00:00Z"), components: 0, project: foreignProject, org: otherOrg);

        var unknown = await ListAsync(world, project: Guid.CreateVersion7());
        var deleted = await ListAsync(world, project: sibling);
        var foreign = await ListAsync(world, project: foreignProject);

        foreach (var answer in new[] { unknown, deleted, foreign })
        {
            answer.Status.ShouldBe(HttpStatusCode.NotFound);
            answer.ErrorCode.ShouldBe("not_found");
        }

        Envelope(deleted).ShouldBe(Envelope(unknown), "a soft-deleted project is the unknown project");
        Envelope(foreign).ShouldBe(Envelope(unknown), "an existence oracle is a leak even when only the code matches");
    }

    [Fact]
    public async Task ListReleases_ComponentCount_ZeroOneAndMany()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var empty = await InsertReleaseAsync(world, "zero-components", At("2026-02-01T09:00:00Z"), components: 0);
        var one = await ReleaseIntegrationTests.ReleaseWithAsync(world, "one-component", "active", ("web", 'a'));
        var many = await ReleaseIntegrationTests.ReleaseWithAsync(
            world, "many-components", "active", ("web", 'a'), ("api", 'b'), ("worker", 'c'));

        var answer = await ListAsync(world, "limit=50");

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var counts = Items(answer).ToDictionary(
            item => item.GetProperty("release_id").GetGuid(),
            item => item.GetProperty("component_count").GetInt32());
        counts[empty].ShouldBe(0);
        counts[one].ShouldBe(1);
        counts[many].ShouldBe(3);
    }

    [Fact]
    public async Task ListReleases_BadCursorOrLimit_422()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        await InsertReleaseAsync(world, "present", At("2026-02-01T10:00:00Z"));

        var ascending = KeysetCursor.Encode(At("2026-02-01T10:00:00Z"), Guid.CreateVersion7());
        foreach (var cursor in new[] { "not-a-cursor", ascending, "d.not-a-uuid" })
        {
            var answer = await ListAsync(world, $"limit=1&cursor={Escape(cursor)}");
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, cursor);
            answer.ErrorCode.ShouldBe("request_invalid");
            Details(answer).ShouldContain(detail =>
                detail.GetProperty("path").GetString() == "cursor" && detail.GetProperty("reason").GetString() == "malformed");
        }

        foreach (var limit in new[] { "0", "201", "-1", "abc", "1.5" })
        {
            var answer = await ListAsync(world, $"limit={Uri.EscapeDataString(limit)}");
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, limit);
            answer.ErrorCode.ShouldBe("request_invalid");
            Details(answer).ShouldContain(detail =>
                detail.GetProperty("path").GetString() == "limit" && detail.GetProperty("reason").GetString() == "out_of_range");
        }

        // Blank query values are absent, and the boundary sizes are accepted.
        (await ListAsync(world, "cursor=&limit=")).Status.ShouldBe(HttpStatusCode.OK);
        (await ListAsync(world, "limit=1")).Status.ShouldBe(HttpStatusCode.OK);
        (await ListAsync(world, "limit=200")).Status.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>One fixed instant parsed from an ISO-8601 UTC text.</summary>
    private static DateTimeOffset At(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

    /// <summary>
    /// Seeds one release row with the given creation time and optional components, as the owner. Components are only
    /// accepted while the release is a draft, and only a release with components can be activated.
    /// </summary>
    private async Task<Guid> InsertReleaseAsync(
        RunCreationTests.World world,
        string name,
        DateTimeOffset createdAt,
        int components = 1,
        Guid? project = null,
        bool activate = true,
        Guid? org = null)
    {
        var id = Guid.CreateVersion7();
        var stamp = createdAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
        var parts = Enumerable.Range(0, components).Select(index =>
            $"('{Guid.CreateVersion7():D}', '{world.Org:D}', '{id:D}', 'c{index}', 'sha256:{new string((char)('a' + index), 64)}', '{world.EnvironmentRevision:D}')").ToArray();
        var componentSql = parts.Length == 0
            ? string.Empty
            : $"insert into public.release_component (id, org_id, release_id, component_key, digest, environment_revision_id) values {string.Join(", ", parts)};";
        var activateSql = activate && parts.Length > 0
            ? $"update public.release set state = 'active' where id = '{id:D}';"
            : string.Empty;
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.release (id, org_id, project_id, name, state, created_by, created_at)
            values ('{id:D}', '{org ?? world.Org:D}', '{project ?? world.Project:D}', '{name}', 'draft', 'seed', '{stamp}');
            {componentSql}
            {activateSql}
            """);

        return id;
    }

    /// <summary>One <c>GET /v1/projects/{p}/releases</c> as the caller, defaulting to the world's admin and project.</summary>
    internal static Task<ApiAnswer> ListAsync(
        RunCreationTests.World world,
        string query = "",
        Action<HttpRequestHeaders>? caller = null,
        Guid? project = null,
        HttpClient? client = null)
    {
        var path = $"/v1/projects/{project ?? world.Project:D}/releases" + (query.Length == 0 ? string.Empty : "?" + query);

        return (client ?? world.Client).SendAsync(HttpMethod.Get, path, caller ?? world.Admin);
    }

    /// <summary>The <c>items</c> array of a 200 page.</summary>
    internal static IReadOnlyList<JsonElement> Items(ApiAnswer answer) =>
        [.. answer.Body.GetProperty("items").EnumerateArray()];

    /// <summary>The page's <c>next_cursor</c>, or null when the page is the last.</summary>
    internal static string? Cursor(ApiAnswer answer) =>
        answer.Body.GetProperty("next_cursor").ValueKind == JsonValueKind.Null
            ? null
            : answer.Body.GetProperty("next_cursor").GetString();

    /// <summary>The 422/400 <c>details[]</c> array.</summary>
    private static IReadOnlyList<JsonElement> Details(ApiAnswer answer) =>
        [.. answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()];

    /// <summary>A whole refusal envelope with its per-request id normalised, so two 404 bodies can be compared.</summary>
    private static string Envelope(ApiAnswer answer)
    {
        var root = JsonNode.Parse(answer.Body.GetRawText())?.AsObject()
            ?? throw new InvalidOperationException("the refusal body is not a JSON object");
        var error = root["error"]?.AsObject()
            ?? throw new InvalidOperationException("the refusal body carries no error object");
        error["request_id"] = "normalised";

        return root.ToJsonString();
    }

    private static string Escape(string cursor) => Uri.EscapeDataString(cursor);
}
