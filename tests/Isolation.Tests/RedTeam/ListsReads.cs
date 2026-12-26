using System.Net;
using System.Text.Json;
using Isolation.Tests.Api;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>The reads the list attacks share: the right caller, the page walk, the markers of a side.</summary>
internal static class ListsReads
{
    // A walk that never ends is a broken cursor, not a long list.
    private const int PageCap = 500;

    /// <summary>The member of <paramref name="side"/>'s org who may read <paramref name="route"/>.</summary>
    public static HttpClient Client(RedTeamFixture red, ListsRoute route, ListsSide side) =>
        red.Factory.MemberClient(route.Triage ? side.Org.User("qa_engineer") : side.Org.Admin, side.Org.Id);

    /// <summary><paramref name="url"/> with one more query member.</summary>
    public static string With(string url, string name, string value) =>
        $"{url}{(url.Contains('?', StringComparison.Ordinal) ? '&' : '?')}{name}={Uri.EscapeDataString(value)}";

    /// <summary>
    /// Every page of the collection at <paramref name="url"/>, each answered 200 and given to
    /// <paramref name="check"/> with its headers checked for victim markers.
    /// </summary>
    public static async Task<List<string>> PagesAsync(
        RedTeamFixture red, HttpClient client, ListsRoute route, string url, Action<string> check)
    {
        var pages = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var next = route.Paged ? With(url, "limit", "2") : url;
        while (true)
        {
            using var response = await client.GetAsync(next, TestContext.Current.CancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, $"GET {next}: {body}");
            body = await red.Victim.AssertNoForeignAsync(response, $"GET {next}").ConfigureAwait(false);
            check(body);
            pages.Add(body);
            if (!route.Paged || NextCursor(route, body) is not { } cursor)
            {
                return pages;
            }

            seen.Add(cursor).ShouldBeTrue($"GET {next}: the cursor repeats");
            pages.Count.ShouldBeLessThan(PageCap, $"GET {url}: the walk does not end");
            next = With(With(url, "limit", "2"), route.Cursor, cursor);
        }
    }

    /// <summary>The cursor after a first page of one row, which every paged route here has two of.</summary>
    public static async Task<string> FirstCursorAsync(HttpClient client, ListsRoute route, string url)
    {
        var first = With(url, "limit", "1");
        using var response = await client.GetAsync(first, TestContext.Current.CancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"GET {first}: {body}");
        return NextCursor(route, body).ShouldNotBeNull($"GET {first} gave no cursor to replay: {body}");
    }

    /// <summary>The rows of every page as raw text; a whole-body collection is one row per page.</summary>
    public static List<string> Rows(ListsRoute route, IEnumerable<string> pages)
    {
        if (route.Items is not { } member)
        {
            return [.. pages];
        }

        var rows = new List<string>();
        foreach (var page in pages)
        {
            using var body = JsonDocument.Parse(page);
            rows.AddRange(body.RootElement.GetProperty(member).EnumerateArray().Select(row => row.GetRawText()));
        }

        return rows;
    }

    /// <summary>
    /// Fails when <paramref name="text"/> names a row of the sibling project. A route that reads across the
    /// organization, or a shared catalogue, holds them by design.
    /// </summary>
    public static void AssertNoSibling(RedTeamFixture red, ListsRoute route, string text, string context, params Guid[] sent)
    {
        if (route.OrgWide || route.Global)
        {
            return;
        }

        red.Sibling.AssertNoForeign(text, context, sent);
        AssertNoText(red.ListsSibling, text, context);
    }

    /// <summary>Fails when <paramref name="text"/> holds a seeded name or execution key of <paramref name="side"/>.</summary>
    public static void AssertNoText(ListsSide side, string text, string context)
    {
        foreach (var marker in Texts(side))
        {
            text.ShouldNotContain(marker, Case.Insensitive, $"{context}: the answer carries text of another scope");
        }
    }

    /// <summary>Whether one row of <paramref name="rows"/> belongs to <paramref name="side"/>.</summary>
    public static async Task<bool> HoldsOwnAsync(
        RedTeamFixture red, ListsRoute route, ListsSide side, IReadOnlyList<string> rows)
    {
        await using var db = await red.OpenSuperuserAsync().ConfigureAwait(false);
        var token = TestContext.Current.CancellationToken;
        var own = route.OrgWide
            ? await Victim.UuidsOfOrgAsync(db, side.Org.Id, token).ConfigureAwait(false)
            : await Victim.UuidsOfProjectAsync(db, side.Org.Id, side.Project.Id, token).ConfigureAwait(false);
        var markers = own.Select(id => id.ToString()).Concat(Texts(side)).ToArray();
        return rows.Any(row => markers.Any(marker => row.Contains(marker, StringComparison.OrdinalIgnoreCase)));
    }

    private static IEnumerable<string> Texts(ListsSide side) =>
        new[] { side.Tag }.Concat(Enumerable.Range(1, 2).Select(side.ExecutionKey));

    private static string? NextCursor(ListsRoute route, string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty(route.Next, out var next) && next.ValueKind == JsonValueKind.String
            ? next.GetString()
            : null;
    }
}
