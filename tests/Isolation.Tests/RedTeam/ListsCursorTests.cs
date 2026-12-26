using System.Net;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>A cursor is a position, not a permission: one taken elsewhere opens nothing.</summary>
[Collection(RedTeamSuite.Name)]
[Trait("Category", "Docker")]
public sealed class ListsCursorTests(RedTeamFixture red) : RedTeamTest(red)
{
    private static readonly ListsRoute[] Cursored = [.. ListsRoutes.All.Where(route => route.Paged && !route.Global)];

    /// <summary>The paged routes over tenant rows.</summary>
    public static TheoryData<string> Paged => new(Cursored.Select(route => route.Template));

    [Theory]
    [MemberData(nameof(Paged))]
    [Attack(AttackClass.ListsAndCursors)]
    public async Task Cursor_FromVictimSiblingOrAnotherRoute_IsRefusedOrAnswersOwnRows(string template)
    {
        var route = ListsRoutes.Of(template);
        var home = Red.ListsHome;
        var url = route.Url(home);
        using var client = ListsReads.Client(Red, route, home);

        // The control: the route's own cursor is accepted, so a refusal below is about where one came from.
        var own = ListsReads.With(url, route.Cursor, await ListsReads.FirstCursorAsync(client, route, url));
        using (var accepted = await client.GetAsync(own, TestContext.Current.CancellationToken))
        {
            accepted.StatusCode.ShouldBe(HttpStatusCode.OK, $"GET {own}");
        }

        foreach (var (source, cursor) in await ForeignCursorsAsync(client, route))
        {
            var replay = ListsReads.With(url, route.Cursor, cursor);
            var context = $"GET {replay} with the cursor of {source}";
            using var response = await client.GetAsync(replay, TestContext.Current.CancellationToken);
            var body = await Red.Victim.AssertNoForeignAsync(response, context);
            ListsReads.AssertNoText(Red.ListsVictim, body, context);
            ListsReads.AssertNoSibling(Red, route, body, context);
            if (!response.IsSuccessStatusCode)
            {
                ((int)response.StatusCode).ShouldBeInRange(400, 499, $"{context}: {body}");
            }
        }
    }

    private async Task<List<(string Source, string Cursor)>> ForeignCursorsAsync(HttpClient client, ListsRoute route)
    {
        var cursors = new List<(string, string)>();
        var victim = Red.ListsVictim;
        using (var theirs = ListsReads.Client(Red, route, victim))
        {
            cursors.Add(("the victim's same list", await ListsReads.FirstCursorAsync(theirs, route, route.Url(victim))));
        }

        // The next route of the table: same encoding family, another keyset.
        var other = Cursored[(Array.IndexOf(Cursored, route) + 1) % Cursored.Length];
        using (var theirs = ListsReads.Client(Red, other, victim))
        {
            cursors.Add(($"the victim's {other.Template}", await ListsReads.FirstCursorAsync(theirs, other, other.Url(victim))));
        }

        if (!route.OrgWide)
        {
            var sibling = Red.ListsSibling;
            cursors.Add(("the sibling project's same list", await ListsReads.FirstCursorAsync(client, route, route.Url(sibling))));
        }

        return cursors;
    }
}
