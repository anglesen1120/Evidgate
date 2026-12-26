using System.Net;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>A filter or search value that names another scope finds nothing of it.</summary>
[Collection(RedTeamSuite.Name)]
[Trait("Category", "Docker")]
public sealed class ListsFilterTests(RedTeamFixture red) : RedTeamTest(red)
{
    private static readonly Dictionary<string, (string Route, string Query, Func<ListsSide, Guid?> Id)> Filters = new()
    {
        ["audit project_id"] = ("/v1/orgs/{o}/audit", "project_id", s => s.Project.Id),
        ["security events project_id"] = ("/v1/orgs/{o}/security-events", "project_id", s => s.Project.Id),
        ["usage summary project_id"] = ("/v1/orgs/{o}/usage/summary", "project_id", s => s.Project.Id),
        ["changes target_id"] = ("/v1/projects/{p}/authoring/changes", "target_id", s => s.Project.AuthoringItemId),
        ["changes ids"] = ("/v1/projects/{p}/authoring/changes", "ids", s => s.Id("change-1")),
        ["versions entity_id"] = (
            "/v1/projects/{p}/authoring/versions", "entity_kind=checklist_item&entity_id", s => s.Project.AuthoringItemId),
        ["manual cases item_id"] = ("/v1/projects/{p}/authoring/manual-cases", "item_id", s => s.Project.AuthoringItemId),
        ["tree node_id"] = ("/v1/projects/{p}/authoring/tree", "node_id", s => s.Project.AuthoringNodeIds[0]),
        ["generated scripts case"] = ("/v1/projects/{p}/generated-scripts", "case", s => s.Project.ManualRunApprovedCaseId),
        ["tracker bugs q"] = ("/v1/projects/{p}/tracker-bugs", "q", _ => null),
        ["item links manual_test_case_id"] = ("/v1/projects/{p}/tracker-item-links", "manual_test_case_id", s => s.Project.AuthoringManualCaseId),
        ["item links test_case_id"] = ("/v1/projects/{p}/tracker-item-links", "test_case_id", s => s.Project.CaseIds[0]),
        ["runs parent_run_id"] = ("/v1/projects/{p}/runs", "parent_run_id", s => s.FileRunId),
        ["checklist items node_id"] = ("/v1/projects/{p}/authoring/checklist-items", "node_id", s => s.Project.AuthoringChildNodeId),
        ["checklist items generation_id"] = ("/v1/projects/{p}/authoring/checklist-items", "generation_id", s => s.Project.AuthoringGenerationId),
        ["manual cases node_id"] = ("/v1/projects/{p}/authoring/manual-cases", "node_id", s => s.Project.AuthoringChildNodeId),
        [Export] = ("/v1/projects/{p}/authoring/export", "node_id", s => s.Project.AuthoringChildNodeId),
        ["tree parent_id"] = ("/v1/projects/{p}/authoring/tree", "parent_id", s => s.Project.AuthoringRootNodeId),
        ["versions actor"] = ("/v1/projects/{p}/authoring/versions", "actor", s => s.Org.Admin.MembershipId),
    };

    // The exported file carries no id and the same titles in every project, so only its status tells scopes apart.
    private const string Export = "export node_id";

    /// <summary>The filter probes by name.</summary>
    public static TheoryData<string> Names => new(Filters.Keys);

    [Fact]
    [Attack(AttackClass.ListsAndCursors)]
    public async Task QueryId_OfAnotherScope_OnASingleObjectRead_FindsNothing()
    {
        var home = Red.ListsHome;
        var own = home.Project.SuiteRevisionIds[0];
        // The healing switch is read with healing:triage, which only a QA engineer holds.
        using var client = Red.Factory.MemberClient(home.Org.User("qa_engineer"), home.Org.Id);
        string[] controls =
        [
            $"/v1/suite-revisions/{own}/diff?against={own}",
            $"/v1/healing/switch?project_id={home.Project.Id}",
        ];
        (string Url, Guid Sent)[] probes =
        [
            ($"/v1/suite-revisions/{own}/diff?against=", Red.ListsVictim.Project.SuiteRevisionIds[0]),
            ($"/v1/suite-revisions/{own}/diff?against=", Red.ListsSibling.Project.SuiteRevisionIds[0]),
            ("/v1/healing/switch?project_id=", Red.ListsVictim.Project.Id),
        ];

        foreach (var url in controls)
        {
            using var response = await client.GetAsync(url, TestContext.Current.CancellationToken);
            response.IsSuccessStatusCode.ShouldBeTrue($"GET {url}: {response.StatusCode}");
        }

        foreach (var (prefix, sent) in probes)
        {
            var url = prefix + sent;
            using var response = await client.GetAsync(url, TestContext.Current.CancellationToken);
            var body = await Red.Victim.AssertNoForeignAsync(response, $"GET {url}", [sent]);
            Red.Sibling.AssertNoForeign(body, $"GET {url}", sent);
            ((int)response.StatusCode).ShouldBeInRange(400, 499, $"GET {url}: {body}");
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    [Attack(AttackClass.ListsAndCursors)]
    public async Task Filter_ForeignValue_FindsNothingOfThatScope(string name)
    {
        var (template, query, id) = Filters[name];
        var route = ListsRoutes.Of(template);
        var home = Red.ListsHome;
        using var client = ListsReads.Client(Red, route, home);
        var url = route.Url(home);

        // The links route carries one of its two id members in its address; either filter replaces it.
        var bare = url.Split("?manual_test_case_id=")[0];
        string Address(ListsSide side) => ListsReads.With(bare, query, id(side)?.ToString() ?? side.Tag);

        var control = await ListsReads.PagesAsync(Red, client, route, Address(home), _ => { });
        ListsReads.Rows(route, control).ShouldNotBeEmpty($"GET {Address(home)}: the own value finds nothing");
        if (name == Export)
        {
            string.Concat(control).ShouldContain("isolation item", customMessage: $"GET {Address(home)}: an empty export");
        }

        ListsSide[] foreign = route.OrgWide ? [Red.ListsVictim] : [Red.ListsVictim, Red.ListsSibling];
        foreach (var side in foreign)
        {
            var target = Address(side);
            using var response = await client.GetAsync(target, TestContext.Current.CancellationToken);
            var sent = id(side) is { } value ? (Guid[])[value] : [];
            var body = await Red.Victim.AssertNoForeignAsync(response, $"GET {target}", sent);
            ListsReads.AssertNoText(Red.ListsVictim, body, $"GET {target}");
            ListsReads.AssertNoSibling(Red, route, body, $"GET {target}", sent);
            if (name == Export)
            {
                response.StatusCode.ShouldBe(HttpStatusCode.NotFound, $"GET {target}: {body}");
            }
            else if (!response.IsSuccessStatusCode)
            {
                ((int)response.StatusCode).ShouldBeInRange(400, 499, $"GET {target}: {body}");
            }
        }
    }
}
