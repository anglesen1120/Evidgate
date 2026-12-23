using System.Globalization;
using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Generation from pinned requirements and regression cases from a tracker bug, up to accept: which versions the
/// published items link to, what an unknown label or a failed accept leaves behind, and what the detail read shows.
/// </summary>
public sealed class AuthoringGenerationSourcesAcceptTests(PostgresTenancyFixture database)
    : AuthoringGenerationTestBase(database)
{
    private async Task<(Guid Requirement, Guid Version)> SeedRequirementAsync(
        World world,
        string title = "Checkout total",
        string body = "The total matches the cart.",
        int versionNo = 1)
    {
        var requirement = Guid.CreateVersion7();
        var version = Guid.CreateVersion7();
        await Fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.requirement (id, org_id, project_id, kind, title, feature_node_id, head_version_no)
                values ('{requirement:D}', '{world.Org:D}', '{world.Project:D}', 'user_story', '{title}', '{world.Node:D}', {versionNo});
                insert into public.requirement_version
                    (id, org_id, project_id, requirement_id, version_no, body, content_hash, source)
                values ('{version:D}', '{world.Org:D}', '{world.Project:D}', '{requirement:D}', {versionNo}, '{body}',
                        'sha256:{new string('b', 64)}', 'manual');
                """));
        return (requirement, version);
    }

    private Task AddVersionAsync(World world, Guid requirement, int versionNo, string body) =>
        Fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.requirement_version
                    (id, org_id, project_id, requirement_id, version_no, body, content_hash, source)
                values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', '{requirement:D}', {versionNo}, '{body}',
                        'sha256:{new string('c', 64)}', 'manual');
                update public.requirement set head_version_no = {versionNo} where id = '{requirement:D}';
                """));

    private async Task<Guid> SeedBugAsync(World world, string state = "bug", bool removed = false)
    {
        var connection = Guid.CreateVersion7();
        var bug = Guid.CreateVersion7();
        await Fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.tracker_connection (id, org_id, project_id, provider, access_token_cipher)
                values ('{connection:D}', '{world.Org:D}', '{world.Project:D}', 'linear', 'probe-cipher');
                insert into public.tracker_item
                    (id, org_id, project_id, connection_id, provider_id, provider_key, kind, title, url, is_open, content_hash, removed_at)
                values ('{bug:D}', '{world.Org:D}', '{world.Project:D}', '{connection:D}', 'lin-1', 'ENG-2', '{state}',
                        'Checkout crashes', 'https://linear.app/acme/issue/ENG-2', true, 'sha256:{new string('d', 64)}',
                        {(removed ? "now()" : "null")});
                """));
        return bug;
    }

    private static string ChecklistAnswer(params string[][] refs) =>
        JsonSerializer.Serialize(new
        {
            items = refs.Select((labels, index) => new
            {
                title = string.Create(CultureInfo.InvariantCulture, $"Item {index + 1}"),
                requirement_refs = labels,
            }),
        });

    private static string CasesAnswer(Guid parent, int count) =>
        JsonSerializer.Serialize(new
        {
            cases = Enumerable.Range(0, count).Select(index => new
            {
                checklist_item_id = parent.ToString("D", CultureInfo.InvariantCulture),
                title = string.Create(CultureInfo.InvariantCulture, $"Regression {index + 1}"),
                steps = new[] { new { no = 1, action = "Open the checkout", expected = string.Empty } },
            }),
        });

    private static async Task<(Guid Id, JsonElement Body)> CreateAsync(
        World world,
        HttpClient client,
        object body,
        HttpStatusCode expected = HttpStatusCode.Accepted)
    {
        var created = await client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/authoring/generations",
            As(world),
            body,
            NewKey());
        created.Status.ShouldBe(expected, created.ErrorMessage);
        return (created.Id("generation_id"), created.Body);
    }

    private static object RequirementBody(World world, params Guid[] requirements) => new
    {
        action = "checklist",
        requirement_ids = requirements,
        feature_node_id = world.Node,
        role_profile_ref = new { profile_id = world.Template, version_no = 1, source = "seed" },
    };

    private static object BugBody(World world, Guid bug, Guid parent) => new
    {
        action = "test_case",
        bug_id = bug,
        checklist_item_ids = new[] { parent },
        role_profile_ref = new { profile_id = world.Template, version_no = 1, source = "seed" },
    };

    private static async Task<JsonElement> DetailAsync(World world, HttpClient client, Guid generationId)
    {
        var detail = await client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project:D}/authoring/generations/{generationId:D}", As(world));
        detail.Status.ShouldBe(HttpStatusCode.OK);
        return detail.Body;
    }

    private static Task<ApiAnswer> AcceptAsync(World world, HttpClient client, Guid generationId, JsonElement detail) =>
        client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/authoring/generations/{generationId:D}/accept",
            As(world),
            new
            {
                refs = detail.GetProperty("output_refs").EnumerateArray().Select(entry => new
                {
                    entity_kind = entry.GetProperty("entity_kind").GetString(),
                    entity_id = entry.GetProperty("entity_id").GetGuid(),
                    version_no = entry.GetProperty("version_no").GetInt32(),
                }).ToArray(),
            },
            NewKey(),
            $"\"{detail.GetProperty("version").GetInt32()}\"");

    private Task<int> LinkCountAsync(World world, Guid itemId) =>
        CountAsync(world, $"select count(*)::int from public.requirement_link where org_id = '{world.Org:D}' and checklist_item_id = '{itemId:D}'");

    private Task<string> RequirementLinkVersionAsync(World world, Guid itemId, Guid requirement) =>
        Fixture.ScalarAsync<string>(
            world.Database,
            $"select concat_ws('|', requirement_version_id::text, (select version_no from public.requirement_version where id = requirement_version_id)::text) "
            + $"from public.requirement_link where org_id = '{world.Org:D}' and checklist_item_id = '{itemId:D}' and requirement_id = '{requirement:D}'");

    [Fact]
    public async Task Accept_RequirementRun_LinksOnlyTheNamedPinnedVersion_AndGetShowsThePins()
    {
        await using var world = await SeedWorldAsync(spy => spy.Content = ChecklistAnswer(["R1"], []));
        try
        {
            using var client = world.Api.CreateClient();
            var (first, firstVersion) = await SeedRequirementAsync(world, "First", "Body one");
            var (second, _) = await SeedRequirementAsync(world, "Second", "Body two");
            var (id, created) = await CreateAsync(world, client, RequirementBody(world, first, second));
            await RunAsync(world, id);

            // A newer version of the first requirement after the run does not move the link off the pinned one.
            await AddVersionAsync(world, first, 2, "Body one changed");

            var detail = await DetailAsync(world, client, id);
            detail.GetProperty("state").GetString().ShouldBe("succeeded");
            var requirements = detail.GetProperty("requirements");
            requirements.GetArrayLength().ShouldBe(2);
            requirements[0].GetProperty("label").GetString().ShouldBe("R1");
            requirements[0].GetProperty("requirement_id").GetGuid().ShouldBe(first);
            requirements[0].GetProperty("version_id").GetGuid().ShouldBe(firstVersion);
            requirements[0].GetProperty("version_no").GetInt32().ShouldBe(1);
            requirements[1].GetProperty("label").GetString().ShouldBe("R2");
            requirements[1].GetProperty("requirement_id").GetGuid().ShouldBe(second);
            detail.TryGetProperty("bug_id", out _).ShouldBeFalse();

            var refs = detail.GetProperty("output_refs").EnumerateArray().ToArray();
            refs[0].GetProperty("requirement_refs").EnumerateArray().Select(entry => entry.GetString()).ShouldBe(["R1"]);
            refs[0].GetProperty("dropped_requirement_refs").GetInt32().ShouldBe(0);
            refs[1].GetProperty("requirement_refs").GetArrayLength().ShouldBe(0);

            var accepted = await AcceptAsync(world, client, id, detail);
            accepted.Status.ShouldBe(HttpStatusCode.OK);

            (await LinkCountAsync(world, refs[0].GetProperty("entity_id").GetGuid())).ShouldBe(1);
            (await RequirementLinkVersionAsync(world, refs[0].GetProperty("entity_id").GetGuid(), first))
                .ShouldBe($"{firstVersion:D}|1");
            (await LinkCountAsync(world, refs[1].GetProperty("entity_id").GetGuid())).ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_UnknownLabel_WritesNoLinkAndIsCounted_AndItemWithNoValidLabelIsKeptWithoutLink()
    {
        await using var world = await SeedWorldAsync(spy => spy.Content = ChecklistAnswer(["R1", "R9", "R9"], ["R7"]));
        try
        {
            using var client = world.Api.CreateClient();
            var (requirement, _) = await SeedRequirementAsync(world);
            var (id, _) = await CreateAsync(world, client, RequirementBody(world, requirement));
            await RunAsync(world, id);
            var detail = await DetailAsync(world, client, id);
            var refs = detail.GetProperty("output_refs").EnumerateArray().ToArray();

            refs[0].GetProperty("requirement_refs").EnumerateArray().Select(entry => entry.GetString()).ShouldBe(["R1"]);
            refs[0].GetProperty("dropped_requirement_refs").GetInt32().ShouldBe(2);
            refs[1].GetProperty("requirement_refs").GetArrayLength().ShouldBe(0);
            refs[1].GetProperty("dropped_requirement_refs").GetInt32().ShouldBe(1);

            var accepted = await AcceptAsync(world, client, id, detail);
            accepted.Status.ShouldBe(HttpStatusCode.OK);

            var first = refs[0].GetProperty("entity_id").GetGuid();
            var second = refs[1].GetProperty("entity_id").GetGuid();
            (await LinkCountAsync(world, first)).ShouldBe(1);
            (await LinkCountAsync(world, second)).ShouldBe(0);
            (await Fixture.ScalarAsync<string>(world.Database, $"select state from public.checklist_item where id = '{second:D}'"))
                .ShouldBe("active");
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_CacheHit_LinksThisRunsRequirement_NotTheCachedOne()
    {
        await using var world = await SeedWorldAsync(spy => spy.Content = ChecklistAnswer(["R1"]));
        try
        {
            using var client = world.Api.CreateClient();
            var (first, _) = await SeedRequirementAsync(world, "Same title", "Same body");
            var (id1, _) = await CreateAsync(world, client, RequirementBody(world, first));
            await RunAsync(world, id1);
            (await AcceptAsync(world, client, id1, await DetailAsync(world, client, id1))).Status.ShouldBe(HttpStatusCode.OK);

            // Equal content under another requirement shares the cache key; accepting writes links for the second row.
            var (second, secondVersion) = await SeedRequirementAsync(world, "Same title", "Same body");
            var (id2, _) = await CreateAsync(world, client, RequirementBody(world, second));
            await RunAsync(world, id2);
            var detail = await DetailAsync(world, client, id2);
            detail.GetProperty("cache_hit").GetBoolean().ShouldBeTrue();
            var item = detail.GetProperty("output_refs")[0].GetProperty("entity_id").GetGuid();

            (await AcceptAsync(world, client, id2, detail)).Status.ShouldBe(HttpStatusCode.OK);
            (await RequirementLinkVersionAsync(world, item, second)).ShouldBe($"{secondVersion:D}|1");
            (await LinkCountAsync(world, item)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_LinkInsertFailsHalfway_LeavesNoPublishedItemAndNoLink()
    {
        await using var world = await SeedWorldAsync(spy => spy.Content = ChecklistAnswer(["R1"], ["R1"]));
        var gate = "s744_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12];
        try
        {
            using var client = world.Api.CreateClient();
            var (requirement, _) = await SeedRequirementAsync(world);
            var (id, _) = await CreateAsync(world, client, RequirementBody(world, requirement));
            await RunAsync(world, id);
            var detail = await DetailAsync(world, client, id);
            var refs = detail.GetProperty("output_refs").EnumerateArray().ToArray();
            var first = refs[0].GetProperty("entity_id").GetGuid();

            // The first link succeeds, the second raises only for this test's organization.
            await Fixture.ExecuteAsync(
                world.Database,
                $"""
                create or replace function public.{gate}() returns trigger language plpgsql as $$
                begin
                  if new.org_id = '{world.Org:D}' and new.checklist_item_id = '{refs[1].GetProperty("entity_id").GetGuid():D}' then
                    raise exception 's744 link failure';
                  end if;
                  return new;
                end $$;
                create trigger {gate} before insert on public.requirement_link for each row execute function public.{gate}();
                """);

            var answer = await AcceptAsync(world, client, id, detail);
            answer.Status.ShouldNotBe(HttpStatusCode.OK);

            (await Fixture.ScalarAsync<string>(world.Database, $"select state from public.checklist_item where id = '{first:D}'"))
                .ShouldBe("draft");
            (await CountAsync(world, $"select count(*)::int from public.requirement_link where org_id = '{world.Org:D}'"))
                .ShouldBe(0);
            (await CountAsync(
                world,
                $"select count(*)::int from public.authoring_generation where id = '{id:D}' and accepted_refs is null"))
                .ShouldBe(1);
        }
        finally
        {
            await DropTriggerAsync(world, gate);
            await world.Api.DisposeAsync();
        }
    }

    private Task DropTriggerAsync(World world, string gate) =>
        Fixture.ExecuteAsync(
            world.Database,
            $"""
            drop trigger if exists {gate} on public.requirement_link;
            drop function if exists public.{gate}();
            """);

    [Fact]
    public async Task Accept_BugRun_LinksEachCaseToTheBug_AndGetShowsBugId()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var bug = await SeedBugAsync(world);
            var parent = await SeedItemAsync(world, "Checkout item", state: "active");
            world.Spy.Content = CasesAnswer(parent, 2);
            var (id, _) = await CreateAsync(world, client, BugBody(world, bug, parent));
            await RunAsync(world, id);
            var detail = await DetailAsync(world, client, id);
            detail.GetProperty("state").GetString().ShouldBe("succeeded");
            detail.GetProperty("bug_id").GetGuid().ShouldBe(bug);
            detail.TryGetProperty("requirements", out _).ShouldBeFalse();
            var refs = detail.GetProperty("output_refs").EnumerateArray().ToArray();
            refs.Length.ShouldBe(2);

            (await AcceptAsync(world, client, id, detail)).Status.ShouldBe(HttpStatusCode.OK);

            foreach (var entry in refs)
            {
                var caseId = entry.GetProperty("entity_id").GetGuid();
                (await CountAsync(
                    world,
                    $"select count(*)::int from public.tracker_item_link where org_id = '{world.Org:D}' and tracker_item_id = '{bug:D}' and manual_test_case_id = '{caseId:D}'"))
                    .ShouldBe(1);
            }
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_BugRunParentNoLongerActive_RefusesAndLeavesNothingPublished()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var bug = await SeedBugAsync(world);
            var parent = await SeedItemAsync(world, "Checkout item", state: "active");
            world.Spy.Content = CasesAnswer(parent, 1);
            var (id, _) = await CreateAsync(world, client, BugBody(world, bug, parent));
            await RunAsync(world, id);
            var detail = await DetailAsync(world, client, id);
            var caseId = detail.GetProperty("output_refs")[0].GetProperty("entity_id").GetGuid();

            await Fixture.ExecuteAsync(
                world.Database,
                $"update public.checklist_item set state = 'retired' where id = '{parent:D}'");

            var answer = await AcceptAsync(world, client, id, detail);
            answer.Status.ShouldBe(HttpStatusCode.Conflict);
            (await Fixture.ScalarAsync<string>(world.Database, $"select state from public.manual_test_case where id = '{caseId:D}'"))
                .ShouldBe("draft");
            (await CountAsync(
                world,
                $"select count(*)::int from public.tracker_item_link where org_id = '{world.Org:D}'"))
                .ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Accept_BugLinkInsertFailsHalfway_LeavesNoPublishedCaseAndNoLink()
    {
        await using var world = await SeedWorldAsync();
        var gate = "s744b_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12];
        try
        {
            using var client = world.Api.CreateClient();
            var bug = await SeedBugAsync(world);
            var parent = await SeedItemAsync(world, "Checkout item", state: "active");
            world.Spy.Content = CasesAnswer(parent, 2);
            var (id, _) = await CreateAsync(world, client, BugBody(world, bug, parent));
            await RunAsync(world, id);
            var detail = await DetailAsync(world, client, id);
            var refs = detail.GetProperty("output_refs").EnumerateArray().ToArray();

            await Fixture.ExecuteAsync(
                world.Database,
                $"""
                create or replace function public.{gate}() returns trigger language plpgsql as $$
                begin
                  if new.org_id = '{world.Org:D}' and new.manual_test_case_id = '{refs[1].GetProperty("entity_id").GetGuid():D}' then
                    raise exception 's744 bug link failure';
                  end if;
                  return new;
                end $$;
                create trigger {gate} before insert on public.tracker_item_link for each row execute function public.{gate}();
                """);

            var answer = await AcceptAsync(world, client, id, detail);
            answer.Status.ShouldNotBe(HttpStatusCode.OK);
            (await CountAsync(world, $"select count(*)::int from public.manual_test_case where org_id = '{world.Org:D}' and state <> 'draft'"))
                .ShouldBe(0);
            (await CountAsync(world, $"select count(*)::int from public.tracker_item_link where org_id = '{world.Org:D}'"))
                .ShouldBe(0);
        }
        finally
        {
            await DropBugTriggerAsync(world, gate);
            await world.Api.DisposeAsync();
        }
    }

    private Task DropBugTriggerAsync(World world, string gate) =>
        Fixture.ExecuteAsync(
            world.Database,
            $"""
            drop trigger if exists {gate} on public.tracker_item_link;
            drop function if exists public.{gate}();
            """);

    [Fact]
    public async Task Run_BugAnswerWithMoreThanThreeCases_IsRefusedWhole()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var bug = await SeedBugAsync(world);
            var parent = await SeedItemAsync(world, "Checkout item", state: "active");
            world.Spy.Content = CasesAnswer(parent, 4);
            var (id, _) = await CreateAsync(world, client, BugBody(world, bug, parent));
            await RunAsync(world, id);

            var detail = await DetailAsync(world, client, id);
            detail.GetProperty("state").GetString().ShouldBe("failed");
            detail.GetProperty("outcome_code").GetString().ShouldBe("llm_schema_violation");
            (await CasesAsync(world)).ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }
}
