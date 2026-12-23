using System.Globalization;
using System.Net;
using System.Text;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The list and version-page queries: default page size 50 and maximum 200, keyset cursors that walk the whole list
/// newest first without gaps or repeats, summary-only rows, and 422 refusals for an invalid <c>limit</c>,
/// <c>cursor</c> or <c>version_no</c> with a valid request as the positive control.
/// </summary>
/// <remarks>
/// The rows are seeded directly into the tenant tables for one fresh project, so the pages can hold more than the
/// twenty-profile project quota without going through the create route.
/// </remarks>
[Trait("Category", "Docker")]
public sealed class RoleProfileQueryTests : IClassFixture<TenancyHostPool>
{
    private static readonly DateTimeOffset BaseTime = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public RoleProfileQueryTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    {
        _fixture = fixture;
        _hosts = hosts;
    }

    /// <summary>The default page returns 50 of 55 newest first, the cursor returns the rest with no gaps, and 200 returns all.</summary>
    [Fact]
    public async Task List_DefaultFifty_MaxTwoHundred_NoGaps()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        await SeedProfilesAsync(world, 55);

        var first = await RoleProfileCalls.GetAsync(world, world.Profiles);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        var firstItems = RoleProfileCalls.Items(first);
        firstItems.Count.ShouldBe(50, "the default page size is 50");
        firstItems[0].GetProperty("name").GetString().ShouldBe("Seeded profile 54", "the list is newest first");
        firstItems[0].GetProperty("version_no").GetInt32().ShouldBe(1);
        firstItems[0].GetProperty("updated_at").GetDateTimeOffset().ShouldBe(BaseTime.AddMinutes(54).AddSeconds(1));
        firstItems[0].GetProperty("created_at").GetDateTimeOffset().ShouldBe(BaseTime.AddMinutes(54));
        firstItems[0].TryGetProperty("content", out _).ShouldBeFalse("a summary carries no document");
        var cursor = RoleProfileCalls.NextCursor(first);
        cursor.ShouldNotBeNullOrWhiteSpace("rows remain after the default page");

        var second = await RoleProfileCalls.GetAsync(
            world, world.Profiles + "?cursor=" + Uri.EscapeDataString(cursor!));
        second.Status.ShouldBe(HttpStatusCode.OK, second.ErrorMessage);
        var secondItems = RoleProfileCalls.Items(second);
        secondItems.Count.ShouldBe(5);
        RoleProfileCalls.NextCursor(second).ShouldBeNull("the last page carries no cursor");
        var names = firstItems.Concat(secondItems).Select(item => item.GetProperty("name").GetString()).ToList();
        names.ShouldBe([.. Enumerable.Range(0, 55).Reverse().Select(index => $"Seeded profile {index:D2}")], "every row once, newest first");

        var max = await RoleProfileCalls.GetAsync(world, world.Profiles + "?limit=200");
        max.Status.ShouldBe(HttpStatusCode.OK, max.ErrorMessage);
        RoleProfileCalls.Items(max).Count.ShouldBe(55, "200 is accepted and returns all rows");
        RoleProfileCalls.NextCursor(max).ShouldBeNull();
    }

    /// <summary>An invalid limit is 422 on the limit query member; a valid limit is the positive control.</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("201")]
    [InlineData("abc")]
    [InlineData("1.5")]
    public async Task List_InvalidLimit_Is422(string limit)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);

        var refused = await RoleProfileCalls.GetAsync(world, world.Profiles + "?limit=" + limit);

        ShouldRefuseQuery(refused, "limit");
        var accepted = await RoleProfileCalls.GetAsync(world, world.Profiles + "?limit=200");
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
    }

    /// <summary>An unissued cursor is 422 on the cursor query member; a cursor from a real page is accepted.</summary>
    [Fact]
    public async Task List_InvalidCursor_Is422()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        await SeedProfilesAsync(world, 3);

        var garbage = await RoleProfileCalls.GetAsync(world, world.Profiles + "?cursor=not-a-cursor");

        ShouldRefuseQuery(garbage, "cursor");
        var accepted = await RoleProfileCalls.GetAsync(world, world.Profiles + "?limit=2");
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
        var cursor = RoleProfileCalls.NextCursor(accepted);
        cursor.ShouldNotBeNullOrWhiteSpace();
        var second = await RoleProfileCalls.GetAsync(world, world.Profiles + "?limit=2&cursor=" + Uri.EscapeDataString(cursor!));
        second.Status.ShouldBe(HttpStatusCode.OK, second.ErrorMessage);
        RoleProfileCalls.Items(second).Count.ShouldBe(1);
    }

    /// <summary>The versions page defaults to 50 newest first, accepts 200, and pages limits without gaps.</summary>
    [Fact]
    public async Task Versions_DefaultFifty_MaxTwoHundred_NoGaps()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await SeedProfileWithVersionsAsync(world, 55);
        var url = world.VersionsUrl(id);

        var first = await RoleProfileCalls.GetAsync(world, url);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        var firstItems = RoleProfileCalls.Items(first);
        firstItems.Count.ShouldBe(50, "the default page size is 50");
        firstItems[0].GetProperty("version_no").GetInt32().ShouldBe(55, "newest version first");
        firstItems[0].TryGetProperty("content", out _).ShouldBeFalse("a version summary carries no document");
        firstItems[0].GetProperty("author_membership_id").GetGuid().ShouldNotBe(Guid.Empty);
        firstItems[0].GetProperty("content_hash").GetString().ShouldStartWith("sha256:");
        var cursor = RoleProfileCalls.NextCursor(first);
        cursor.ShouldNotBeNullOrWhiteSpace("five versions remain");

        var second = await RoleProfileCalls.GetAsync(world, url + "?cursor=" + Uri.EscapeDataString(cursor!));
        second.Status.ShouldBe(HttpStatusCode.OK, second.ErrorMessage);
        var secondItems = RoleProfileCalls.Items(second);
        secondItems.Count.ShouldBe(5);
        RoleProfileCalls.NextCursor(second).ShouldBeNull();
        var numbers = firstItems.Concat(secondItems).Select(item => item.GetProperty("version_no").GetInt32()).ToList();
        numbers.ShouldBe([.. Enumerable.Range(1, 55).Reverse()], "every version once, newest first");

        var max = await RoleProfileCalls.GetAsync(world, url + "?limit=200");
        max.Status.ShouldBe(HttpStatusCode.OK, max.ErrorMessage);
        RoleProfileCalls.Items(max).Count.ShouldBe(55, "200 is accepted and returns all versions");
        RoleProfileCalls.NextCursor(max).ShouldBeNull();

        var limited = await CollectPagesAsync(world, url, limit: 10, expectedPages: 6);
        limited.Count.ShouldBe(55);
        limited.ShouldBe([.. Enumerable.Range(1, 55).Reverse()], "small pages cover every version exactly once");
    }

    /// <summary>An invalid limit or cursor on the versions page is 422 on its query member.</summary>
    [Theory]
    [InlineData("?limit=0", "limit")]
    [InlineData("?limit=201", "limit")]
    [InlineData("?limit=abc", "limit")]
    [InlineData("?cursor=not-a-cursor", "cursor")]
    public async Task Versions_InvalidQuery_Is422(string query, string member)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);

        var refused = await RoleProfileCalls.GetAsync(world, world.VersionsUrl(id) + query);

        ShouldRefuseQuery(refused, member);
        var accepted = await RoleProfileCalls.GetAsync(world, world.VersionsUrl(id));
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
    }

    /// <summary>A version cursor from another profile or from the profile list is 422; the profile's own cursor is accepted.</summary>
    [Fact]
    public async Task Versions_ForeignCursor_Is422()
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var first = await SeedProfileWithVersionsAsync(world, 3);
        var second = await SeedProfileWithVersionsAsync(world, 3);

        var foreignPage = await RoleProfileCalls.GetAsync(world, world.VersionsUrl(first) + "?limit=1");
        var foreignHistory = RoleProfileCalls.NextCursor(foreignPage);
        foreignHistory.ShouldNotBeNullOrWhiteSpace("the first profile hands out a history cursor");
        var listPage = await RoleProfileCalls.GetAsync(world, world.Profiles + "?limit=1");
        var listCursor = RoleProfileCalls.NextCursor(listPage);
        listCursor.ShouldNotBeNullOrWhiteSpace("the profile list hands out a cursor");

        foreach (var cursor in new[] { foreignHistory!, listCursor! })
        {
            var refused = await RoleProfileCalls.GetAsync(
                world, world.VersionsUrl(second) + "?cursor=" + Uri.EscapeDataString(cursor));
            ShouldRefuseQuery(refused, "cursor");
        }

        var ownPage = await RoleProfileCalls.GetAsync(world, world.VersionsUrl(second) + "?limit=1");
        var ownCursor = RoleProfileCalls.NextCursor(ownPage);
        ownCursor.ShouldNotBeNullOrWhiteSpace();
        var accepted = await RoleProfileCalls.GetAsync(
            world, world.VersionsUrl(second) + "?cursor=" + Uri.EscapeDataString(ownCursor!));
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
        RoleProfileCalls.Items(accepted).Select(item => item.GetProperty("version_no").GetInt32()).ShouldBe([2, 1]);
    }

    /// <summary>An invalid <c>version_no</c> on the profile GET is 422; a known version is 200.</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("1.5")]
    public async Task Profile_InvalidVersionNo_Is422(string version)
    {
        await using var world = await RoleProfileCalls.StartAsync(_fixture, hosts: _hosts);
        var id = await RoleProfileCalls.CreatedAsync(world);

        var refused = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id) + "?version_no=" + version);

        ShouldRefuseQuery(refused, "version_no");
        var accepted = await RoleProfileCalls.GetAsync(world, world.ProfileUrl(id) + "?version_no=1");
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
        accepted.ETag.ShouldBe("\"1\"");
    }

    private static void ShouldRefuseQuery(ApiAnswer answer, string member)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("request_invalid");
        RoleProfileCalls.Details(answer)
            .Any(detail => (detail.Path ?? string.Empty).TrimStart('/') == member)
            .ShouldBeTrue($"one detail names the '{member}' query member: {string.Join(", ", RoleProfileCalls.Details(answer))}");
    }

    private static async Task<List<int>> CollectPagesAsync(RoleProfileCalls.World world, string url, int limit, int expectedPages)
    {
        var numbers = new List<int>();
        string? cursor = null;
        for (var page = 0; page < expectedPages; page++)
        {
            var separator = url.Contains('?') ? "&" : "?";
            var query = $"{separator}limit={limit}" + (cursor is null ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor));
            var answer = await RoleProfileCalls.GetAsync(world, url + query);
            answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
            numbers.AddRange(RoleProfileCalls.Items(answer).Select(item => item.GetProperty("version_no").GetInt32()));
            cursor = RoleProfileCalls.NextCursor(answer);
            if (page < expectedPages - 1)
            {
                cursor.ShouldNotBeNullOrWhiteSpace($"page {page + 1} must hand out a cursor");
            }
        }

        cursor.ShouldBeNull("the last page carries no cursor");

        return numbers;
    }

    private async Task SeedProfilesAsync(RoleProfileCalls.World world, int count)
    {
        var membership = await RoleProfileCalls.MembershipAsync(_fixture, world, world.User);
        var profiles = new StringBuilder();
        var versions = new StringBuilder();
        for (var index = 0; index < count; index++)
        {
            var id = Guid.CreateVersion7();
            var versionId = Guid.CreateVersion7();
            var createdAt = BaseTime.AddMinutes(index);
            var versionAt = createdAt.AddSeconds(1);
            var language = index % 2 == 0 ? "en" : "vi";
            var document = RoleProfileCalls.Document(name: $"Seeded profile {index:D2}", language: language);
            var separator = index == 0 ? string.Empty : ",";
            profiles.Append(separator).Append(CultureInfo.InvariantCulture,
                $"('{id}', '{world.Org}', '{world.Project}', null, null, null, null, timestamptz '{Stamp(createdAt)}')");
            var content = document.ToJsonString();
            var hash = RoleProfileCalls.HashOf(document);
            versions.Append(separator).Append(CultureInfo.InvariantCulture,
                $"('{versionId}', '{world.Org}', '{world.Project}', '{id}', 1, '{content}'::jsonb, false, '{hash}', '{membership}', null, timestamptz '{Stamp(versionAt)}')");
        }

        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.role_profile (id, org_id, project_id, seed_code, seed_version, seed_output_kind, seed_locale, created_at)
            values {profiles};
            insert into public.role_profile_version
              (id, org_id, project_id, profile_id, version_no, content, retired, content_hash, author_membership_id, reason, created_at)
            values {versions};
            """);
    }

    private async Task<Guid> SeedProfileWithVersionsAsync(RoleProfileCalls.World world, int count)
    {
        var membership = await RoleProfileCalls.MembershipAsync(_fixture, world, world.User);
        var id = Guid.CreateVersion7();
        var versions = new StringBuilder();
        for (var number = 1; number <= count; number++)
        {
            var versionId = Guid.CreateVersion7();
            var document = RoleProfileCalls.Document(name: $"Version {number}");
            var createdAt = BaseTime.AddMinutes(number);
            var separator = number == 1 ? string.Empty : ",";
            var content = document.ToJsonString();
            var hash = RoleProfileCalls.HashOf(document);
            versions.Append(separator).Append(CultureInfo.InvariantCulture,
                $"('{versionId}', '{world.Org}', '{world.Project}', '{id}', {number}, '{content}'::jsonb, false, '{hash}', '{membership}', null, timestamptz '{Stamp(createdAt)}')");
        }

        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.role_profile (id, org_id, project_id, seed_code, seed_version, seed_output_kind, seed_locale, created_at)
            values ('{id}', '{world.Org}', '{world.Project}', null, null, null, null, timestamptz '{Stamp(BaseTime)}');
            insert into public.role_profile_version
              (id, org_id, project_id, profile_id, version_no, content, retired, content_hash, author_membership_id, reason, created_at)
            values {versions};
            """);

        return id;
    }

    private static string Stamp(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
