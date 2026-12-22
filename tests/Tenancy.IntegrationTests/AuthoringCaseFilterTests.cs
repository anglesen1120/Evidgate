using System.Net;
using System.Net.Http.Headers;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Route 12's <c>source</c> and <c>owner</c> filters: the pages they return across a cursor, the <c>me</c> form of
/// <c>owner</c>, their refusals, the empty page of another org's member, their combination with <c>covered</c>, and the
/// query plans that keep the filtered page on the two new indexes.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AuthoringCaseFilterTests : IClassFixture<TenancyHostPool>
{
    private const int PageLimit = 2;

    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;
    private readonly ITestOutputHelper _output;

    /// <summary>Wires the shared PostgreSQL fixture, the host pool and the plan output.</summary>
    /// <param name="fixture">The PostgreSQL fixture of the collection.</param>
    /// <param name="hosts">The pooled host factory.</param>
    /// <param name="output">Where the explained plans are printed.</param>
    public AuthoringCaseFilterTests(PostgresTenancyFixture fixture, TenancyHostPool hosts, ITestOutputHelper output) =>
        (_fixture, _hosts, _output) = (fixture, hosts, output);

    /// <summary>Source and owner return the same filtered sets on every cursor page, by uuid and by <c>me</c>, and combine with covered.</summary>
    [Fact]
    public async Task SourceAndOwner_FilterTheCursorPages_AndCombineWithCovered()
    {
        await using var world = await StartAsync();
        var (node, item) = await SeedTreeAsync(world);
        var member = await AddMemberAsync(world, "qa_engineer");
        var founderMembership = await MembershipIdAsync(world, world.User);
        var founderCases = await CreateCasesAsync(world, world.As, item, "Founder", 6);
        var memberCases = await CreateCasesAsync(world, MemberAs(world, member), item, "Member", 4);

        // Three founder and three member cases are ai; one founder case is import; the rest stay manual.
        foreach (var id in founderCases[..3].Concat(memberCases[..3]))
        {
            await SetSourceAsync(world, id, "ai");
        }

        await SetSourceAsync(world, founderCases[3], "import");

        // One founder case and one member case are linked to a live catalog case, for the covered combination.
        var catalog = await SeedCatalogCaseAsync(world, item);
        await LinkAsync(world, founderCases[4], catalog);
        await LinkAsync(world, memberCases[2], catalog);

        var (ai, aiPages) = await WalkAsync(world, world.As, "source=ai");
        ai.ShouldBe([.. founderCases[..3].Concat(memberCases[..3])], ignoreOrder: true);
        aiPages.ShouldBe(3, "six rows at two per page cross three cursor pages");

        var (imported, _) = await WalkAsync(world, world.As, "source=import");
        imported.ShouldBe(new[] { founderCases[3] });

        var (manual, _) = await WalkAsync(world, world.As, "source=manual");
        manual.ShouldBe(new[] { founderCases[4], founderCases[5], memberCases[3] }, ignoreOrder: true);

        // owner by uuid and by me: the founder's six cases across three pages, the member's four across two.
        var (founderByUuid, founderPages) = await WalkAsync(world, world.As, "owner=" + founderMembership.ToString("D"));
        founderByUuid.ShouldBe(founderCases, ignoreOrder: true);
        founderPages.ShouldBe(3);

        var (founderByMe, _) = await WalkAsync(world, world.As, "owner=me");
        founderByMe.ShouldBe(founderCases, ignoreOrder: true);

        var (memberByUuid, memberPages) = await WalkAsync(world, MemberAs(world, member), "owner=" + member.Membership.ToString("D"));
        memberByUuid.ShouldBe(memberCases, ignoreOrder: true);
        memberPages.ShouldBe(2);

        var (memberByMe, _) = await WalkAsync(world, MemberAs(world, member), "owner=me");
        memberByMe.ShouldBe(memberCases, ignoreOrder: true);

        // owner combined with source: the member's three ai cases across two pages.
        var (memberAi, memberAiPages) = await WalkAsync(world, MemberAs(world, member), "owner=me&source=ai");
        memberAi.ShouldBe(memberCases[..3], ignoreOrder: true);
        memberAiPages.ShouldBe(2);

        // owner combined with covered, both sides: f4 and m2 are the linked ones.
        var (founderCovered, _) = await WalkAsync(world, world.As, $"owner={founderMembership:D}&covered=true");
        founderCovered.ShouldBe(new[] { founderCases[4] });

        var (founderUncovered, _) = await WalkAsync(world, world.As, $"owner={founderMembership:D}&covered=false");
        founderUncovered.ShouldBe(founderCases.Where(id => id != founderCases[4]).ToArray(), ignoreOrder: true);

        var (memberCovered, _) = await WalkAsync(world, MemberAs(world, member), "owner=me&covered=true");
        memberCovered.ShouldBe(new[] { memberCases[2] });

        var (memberUncovered, _) = await WalkAsync(world, MemberAs(world, member), "owner=me&covered=false");
        memberUncovered.ShouldBe(new[] { memberCases[0], memberCases[1], memberCases[3] }, ignoreOrder: true);

        var (memberCoveredAi, _) = await WalkAsync(world, MemberAs(world, member), "owner=me&covered=true&source=ai");
        memberCoveredAi.ShouldBe(new[] { memberCases[2] });
    }

    /// <summary>A bad filter value, or <c>me</c> from a caller with no membership, is 422 <c>not_allowed_value</c>.</summary>
    [Fact]
    public async Task BadValues_AndMeWithoutMembership_Are422NotAllowedValue()
    {
        await using var world = await StartAsync();
        var (_, item) = await SeedTreeAsync(world);
        await CreateCasesAsync(world, world.As, item, "Case", 1);

        var badSource = await world.Client.SendAsync(HttpMethod.Get, Cases(world) + "?source=vendor", world.As);

        AssertNotAllowed(badSource, "/source");

        var badOwner = await world.Client.SendAsync(HttpMethod.Get, Cases(world) + "?owner=anyone", world.As);

        AssertNotAllowed(badOwner, "/owner");

        // A caller outside the org's memberships: no membership row means `me` names nobody, so the filter is refused
        // rather than answered as an unfiltered or empty page.
        await using var granted = _hosts.GrantAll(world.Database);
        using var grantedClient = granted.CreateClient();
        var stranger = Guid.CreateVersion7();
        var noMembership = await grantedClient.SendAsync(
            HttpMethod.Get, Cases(world) + "?owner=me", TenancyApiFactory.Caller(org: world.Org, user: stranger));

        AssertNotAllowed(noMembership, "/owner");
    }

    /// <summary>Another org's membership id is a valid uuid and matches no case of this project: an empty page.</summary>
    [Fact]
    public async Task AnotherOrgsMemberId_GivesAnEmptyPage()
    {
        await using var world = await StartAsync();
        var (_, item) = await SeedTreeAsync(world);
        await CreateCasesAsync(world, world.As, item, "Case", 2);

        var otherFounder = Guid.CreateVersion7();
        var otherOrg = await CreateOrgAsync(world.Client, otherFounder, Unique.Slug("other-filter"));
        await CreateProjectAsync(world.Client, otherFounder, otherOrg, Unique.Slug("other-project"));
        var foreignMembership = await _fixture.ScalarAsync<Guid>(
            world.Database,
            $"select id from public.membership where org_id = '{otherOrg:D}' and user_id = '{otherFounder:D}' and status = 'active'");

        var answer = await world.Client.SendAsync(
            HttpMethod.Get, Cases(world) + "?owner=" + foreignMembership.ToString("D"), world.As);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("items").GetArrayLength().ShouldBe(0);
        answer.Body.GetProperty("next_cursor").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
    }

    /// <summary>
    /// The filtered pages are index-served: <c>source</c> through <c>manual_test_case_source_idx</c>, <c>owner</c> through
    /// <c>authoring_version_case_creator_idx</c>, with no sequential scan of <c>manual_test_case</c> or
    /// <c>authoring_version</c>.
    /// </summary>
    [Fact]
    public async Task QueryPlan_FilteredPages_UseTheIndexes_AndNeverScanAllVersions()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        var tree = await AuthoringLinkTestData.SeedTreeAsync(_fixture, database);
        var owner = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var ownerUser = Guid.CreateVersion7();
        var otherUser = Guid.CreateVersion7();

        // 5000 cases with 10 in `import` and 10 owned by one member; four version rows each, so the creator index's
        // partial predicate (version_no = 1) has 20 000 rows to skip.
        await _fixture.ExecuteAsync(
            database,
            $$"""
            insert into public."user" (id, email) values
                ('{{ownerUser:D}}', 'owner-{{ownerUser:N}}@example.test'),
                ('{{otherUser:D}}', 'other-{{otherUser:N}}@example.test');
            insert into public.membership (id, org_id, user_id, invited_email, status) values
                ('{{owner:D}}', '{{tree.Org:D}}', '{{ownerUser:D}}', 'owner-{{ownerUser:N}}@example.test', 'active'),
                ('{{other:D}}', '{{tree.Org:D}}', '{{otherUser:D}}', 'other-{{otherUser:N}}@example.test', 'active');
            insert into public.manual_test_case
                (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
            select md5('case-' || g)::uuid, '{{tree.Org:D}}', '{{tree.Project:D}}', '{{tree.Item:D}}',
                   'BULK-' || lpad(g::text, 5, '0'), 'Bulk ' || g,
                   '{"steps":[]}'::jsonb, 'high', 'draft',
                   case when g <= 10 then 'import' else 'manual' end
              from generate_series(1, 5000) g;
            insert into public.authoring_version
                (id, org_id, project_id, entity_kind, entity_id, version_no, batch_id, change_kind, content,
                 content_hash, source, author_membership_id)
            select gen_random_uuid(), '{{tree.Org:D}}', '{{tree.Project:D}}', 'manual_test_case',
                   md5('case-' || g)::uuid, n, gen_random_uuid(), 'create', '{}'::jsonb,
                   'sha256:' || repeat('a', 64), 'manual',
                   case when g <= 10 and n = 1 then '{{owner:D}}'::uuid else '{{other:D}}'::uuid end
              from generate_series(1, 5000) g cross join generate_series(1, 4) n;
            analyze public.manual_test_case;
            analyze public.checklist_item;
            analyze public.authoring_version;
            """);

        var sourcePlan = await ExplainAsync(database, tree, AuthoringManualCaseReadSql.CasesBySourceFirstPage, source: "import");
        _output.WriteLine("source filter plan:\n" + sourcePlan);
        var sourceNodes = AuthoringTimelineTests.PlanNodes(sourcePlan);
        sourceNodes.IndexNames.ShouldContain("manual_test_case_source_idx");
        sourceNodes.SequentialScanRelations.ShouldNotContain("manual_test_case", "the source filter reads the index");
        sourceNodes.SequentialScanRelations.ShouldNotContain("authoring_version");

        var ownerPlan = await ExplainAsync(database, tree, AuthoringManualCaseReadSql.CasesByOwnerFirstPage, owner: owner);
        _output.WriteLine("owner filter plan:\n" + ownerPlan);
        var ownerNodes = AuthoringTimelineTests.PlanNodes(ownerPlan);
        ownerNodes.IndexNames.ShouldContain("authoring_version_case_creator_idx");
        ownerNodes.SequentialScanRelations.ShouldNotContain("authoring_version", "the owner filter never scans all versions");
        ownerNodes.SequentialScanRelations.ShouldNotContain("manual_test_case");

        // owner and source on the same next page: still driven by the creator index.
        var combinedPlan = await ExplainAsync(database, tree, AuthoringManualCaseReadSql.CasesByOwnerNextPage, source: "import", owner: owner);
        _output.WriteLine("owner + source next-page plan:\n" + combinedPlan);
        var combinedNodes = AuthoringTimelineTests.PlanNodes(combinedPlan);
        combinedNodes.IndexNames.ShouldContain("authoring_version_case_creator_idx");
        combinedNodes.SequentialScanRelations.ShouldNotContain("authoring_version");
        combinedNodes.SequentialScanRelations.ShouldNotContain("manual_test_case");
    }

    // ------------------------------------------------------------------ helpers

    private sealed record World(TenancyApiFactory Api, HttpClient Client, string Database, Guid User, Guid Org, Guid Project) : IAsyncDisposable
    {
        /// <summary>The founder's headers.</summary>
        public Action<HttpRequestHeaders> As => TenancyApiFactory.Resolved(user: User, orgHeader: Org);

        /// <summary>The authoring group of the project.</summary>
        public string Authoring => $"/v1/projects/{Project:D}/authoring";

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Api.DisposeAsync();
        }
    }

    private sealed record Member(Guid User, Guid Membership);

    private static string Cases(World world) => world.Authoring + "/manual-cases";

    private static Action<HttpRequestHeaders> MemberAs(World world, Member member) =>
        TenancyApiFactory.Resolved(user: member.User, orgHeader: world.Org);

    private static void AssertNotAllowed(ApiAnswer answer, string path)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("request_invalid");
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == path
            && detail.GetProperty("reason").GetString() == "not_allowed_value");
    }

    private async Task<World> StartAsync()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var api = TenancyApiFactory.RealResolver(_fixture.AppConnectionString(database));
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("filter"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("cases"));
        return new World(api, client, database, user, org, project);
    }

    private static async Task<(Guid Node, Guid Item)> SeedTreeAsync(World world)
    {
        Guid? parent = null;
        foreach (var kind in new[] { "module", "feature", "category" })
        {
            var created = await world.Client.SendAsync(
                HttpMethod.Post, world.Authoring + "/nodes", world.As, new { parent_id = parent, kind, title = Unique.Slug(kind) }, NewKey());
            created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
            parent = created.Id("node_id");
        }

        var node = parent!.Value;
        var item = await world.Client.SendAsync(
            HttpMethod.Post, world.Authoring + "/checklist-items", world.As, new { node_id = node, title = "Pay online", priority = "high" }, NewKey());
        item.Status.ShouldBe(HttpStatusCode.Created, item.ErrorMessage);
        return (node, item.Id("item_id"));
    }

    private async Task<Member> AddMemberAsync(World world, string roleCode)
    {
        var user = Guid.CreateVersion7();
        var membership = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public."user" (id, email) values ('{user:D}', 'member-{user:N}@example.test');
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values ('{membership:D}', '{world.Org:D}', '{user:D}', 'member-{user:N}@example.test', 'active');
            """);

        var role = await _fixture.ScalarAsync<Guid>(
            world.Database, $"select id from public.role where code = '{roleCode}' and org_id is null");
        var granted = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/orgs/{world.Org:D}/memberships/{membership:D}/roles", world.As, new { role_id = role }, NewKey());

        granted.Status.ShouldBe(HttpStatusCode.OK, granted.ErrorMessage);
        return new Member(user, membership);
    }

    private async Task<Guid> MembershipIdAsync(World world, Guid user) =>
        await _fixture.ScalarAsync<Guid>(
            world.Database,
            $"select id from public.membership where org_id = '{world.Org:D}' and user_id = '{user:D}' and status = 'active'");

    private static async Task<Guid[]> CreateCasesAsync(World world, Action<HttpRequestHeaders> caller, Guid item, string prefix, int count)
    {
        var ids = new List<Guid>(count);
        for (var index = 0; index < count; index++)
        {
            var created = await world.Client.SendAsync(
                HttpMethod.Post,
                Cases(world),
                caller,
                new
                {
                    checklist_item_id = item,
                    title = $"{prefix} case {index}",
                    steps = new[] { new { no = 1, action = "Open the cart", expected = "The cart is shown" } },
                    priority = "high",
                },
                NewKey());

            created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
            ids.Add(created.Id("case_id"));
        }

        return [.. ids];
    }

    private Task SetSourceAsync(World world, Guid caseId, string source) =>
        _fixture.ExecuteAsync(world.Database, $"update public.manual_test_case set source = '{source}' where id = '{caseId:D}'");

    private async Task<Guid> SeedCatalogCaseAsync(World world, Guid item)
    {
        var tree = new AuthoringLinkTree(world.Org, world.Project, item);
        return await AuthoringLinkTestData.SeedCatalogCaseAsync(_fixture, world.Database, tree);
    }

    private Task LinkAsync(World world, Guid manualCase, Guid catalogCase) =>
        _fixture.ExecuteAsync(
            world.Database,
            "insert into public.manual_case_link (id, org_id, project_id, manual_test_case_id, test_case_id) values "
            + $"('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', '{manualCase:D}', '{catalogCase:D}')");

    /// <summary>Walks every cursor page of one filtered query and asserts the page chain is total and in <c>(code, id)</c> order.</summary>
    private static async Task<(Guid[] Ids, int Pages)> WalkAsync(World world, Action<HttpRequestHeaders> caller, string query)
    {
        var ids = new List<Guid>();
        string? cursor = null;
        string? previousCode = null;
        var pages = 0;

        while (true)
        {
            var url = Cases(world) + $"?limit={PageLimit}&" + query
                + (cursor is null ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor));
            var answer = await world.Client.SendAsync(HttpMethod.Get, url, caller);

            answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
            pages++;

            foreach (var row in answer.Body.GetProperty("items").EnumerateArray())
            {
                var code = row.GetProperty("code").GetString()!;
                var id = row.GetProperty("case_id").GetGuid();
                if (previousCode is not null)
                {
                    string.Compare(previousCode, code, StringComparison.Ordinal).ShouldBeLessThanOrEqualTo(0, "the page chain stays in code order");
                }

                previousCode = code;
                ids.Add(id);
            }

            cursor = answer.Body.GetProperty("next_cursor").ValueKind == System.Text.Json.JsonValueKind.String
                ? answer.Body.GetProperty("next_cursor").GetString()
                : null;
            if (cursor is null)
            {
                break;
            }

            pages.ShouldBeLessThan(20, "the cursor chain terminates");
        }

        ids.Distinct().Count().ShouldBe(ids.Count, "a cursor walk never repeats a case");
        return (ids.ToArray(), pages);
    }

    /// <summary>Explains a filtered page statement with the handler's parameters bound under the app role.</summary>
    private async Task<string> ExplainAsync(
        string database,
        AuthoringLinkTree tree,
        string statement,
        string? source = null,
        Guid? owner = null)
    {
        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(database), tree.Org, tree.Project);

        return await scope.ScalarAsync<string>(
            "explain (format json) " + statement,
            ("org_id", tree.Org),
            ("project_id", tree.Project),
            ("item_id", DBNull.Value),
            ("node_id", DBNull.Value),
            ("state", DBNull.Value),
            ("priority", DBNull.Value),
            ("covered", DBNull.Value),
            ("archived_case_ids", Array.Empty<Guid>()),
            ("q", DBNull.Value),
            ("source", source is null ? DBNull.Value : source),
            ("owner", owner is null ? DBNull.Value : owner.Value),
            ("cursor_code", "BULK-00000"),
            ("cursor_id", Guid.Empty),
            ("take", 51));
    }
}
