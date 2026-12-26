using Isolation.Tests.Api;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>Every served collection, read page by page by the attacker: own rows only.</summary>
[Collection(RedTeamSuite.Name)]
[Trait("Category", "Docker")]
public sealed class ListsReadTests(RedTeamFixture red) : RedTeamTest(red)
{
    /// <summary>Every route of the table.</summary>
    public static TheoryData<string> Collections => new(ListsRoutes.All.Select(route => route.Template));

    [Fact]
    [Attack(AttackClass.ListsAndCursors)]
    public void List_ServedGetRoutes_AreEachProbedOrNamedAsNoCollection()
    {
        var served = ServedRouteInventory.From(Red.Factory.Services)
            .Where(route => route.Method == "GET")
            .Select(route => route.Template)
            .ToArray();
        var known = ListsRoutes.All.Select(route => route.Template).Concat(ListsRoutes.NotLists.Keys).ToArray();

        known.GroupBy(template => template).Where(group => group.Count() > 1).Select(group => group.Key)
            .ShouldBeEmpty("a route is classified twice");
        served.Except(known).ShouldBeEmpty("served GET routes with neither a list probe nor a classification");
        known.Except(served).ShouldBeEmpty("classified routes the host no longer serves");
    }

    [Theory]
    [MemberData(nameof(Collections))]
    [Attack(AttackClass.ListsAndCursors)]
    public async Task List_EveryPage_HoldsOwnRowsAndNothingForeign(string template)
    {
        var route = ListsRoutes.Of(template);
        var home = Red.ListsHome;
        var url = route.Url(home);
        using var client = ListsReads.Client(Red, route, home);

        var pages = await ListsReads.PagesAsync(Red, client, route, url, page =>
        {
            ListsReads.AssertNoText(Red.ListsVictim, page, $"GET {url}");
            ListsReads.AssertNoSibling(Red, route, page, $"GET {url}");
        });

        var rows = ListsReads.Rows(route, pages);
        rows.ShouldNotBeEmpty($"GET {url}: an empty list proves nothing");
        if (!route.Global)
        {
            (await ListsReads.HoldsOwnAsync(Red, route, home, rows))
                .ShouldBeTrue($"GET {url}: no row is one of the caller's own\n{string.Join('\n', rows)}");
        }
    }
}
