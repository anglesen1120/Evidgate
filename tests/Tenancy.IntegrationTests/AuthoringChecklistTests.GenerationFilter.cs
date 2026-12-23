using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>The <c>generation_id</c> filter of route 7: the named live items, composed with filters and the keyset.</summary>
public sealed partial class AuthoringChecklistTests
{
    [Fact]
    public async Task GenerationFilter_ReturnsOnlyThatGenerationsItems_AndComposesWithFilters()
    {
        await using var world = await StartAsync();
        var first = await SeedDraftItemAsync(world, 0, "First", priority: "high");
        var second = await SeedDraftItemAsync(world, 1, "Second", priority: "low");
        var other = await SeedDraftItemAsync(world, 2, "Other generation", priority: "high");
        var deleted = await SeedDraftItemAsync(world, 3, "Removed", deleted: true);
        var unnamed = await SeedDraftItemAsync(world, 4, "Unnamed", priority: "high");

        var generation = await SeedGenerationAsync(world, [first, deleted, second]);
        var secondGeneration = await SeedGenerationAsync(world, [other]);

        var page = await GetItemsAsync(world, $"?generation_id={generation:D}");
        page.Status.ShouldBe(HttpStatusCode.OK);
        ItemIds(page).ShouldBe([first, second]);

        var filtered = await GetItemsAsync(world, $"?generation_id={generation:D}&priority=high&state=draft&node_id={world.Category:D}");
        filtered.Status.ShouldBe(HttpStatusCode.OK);
        ItemIds(filtered).ShouldBe([first]);

        var otherPage = await GetItemsAsync(world, $"?generation_id={secondGeneration:D}");
        otherPage.Status.ShouldBe(HttpStatusCode.OK);
        ItemIds(otherPage).ShouldBe([other]);

        var unknown = await GetItemsAsync(world, $"?generation_id={Guid.CreateVersion7():D}");
        unknown.Status.ShouldBe(HttpStatusCode.OK);
        ItemIds(unknown).ShouldBeEmpty();
        unknown.Body.GetProperty("next_cursor").ValueKind.ShouldBe(JsonValueKind.Null);

        var all = await GetItemsAsync(world, string.Empty);
        all.Status.ShouldBe(HttpStatusCode.OK);
        ItemIds(all).ShouldBe([first, second, other, unnamed]);
    }

    [Fact]
    public async Task GenerationFilter_TenantAndProjectIsolation_SameGenerationIdReturnsNothingElsewhere()
    {
        await using var world = await StartAsync();
        var own = await SeedDraftItemAsync(world, 0, "Own item");

        var otherProject = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("checkout"));
        var otherProjectNode = Guid.CreateVersion7();
        await SeedNodeAsync(world.Database, otherProjectNode, world.Org, otherProject, "Payment");
        var otherProjectItem = await SeedDraftItemAsync(
            world, 0, "Other project item", project: otherProject, node: otherProjectNode);

        var otherUser = Guid.CreateVersion7();
        var otherOrg = await CreateOrgAsync(world.Client, otherUser, Unique.Slug("other"));
        var otherOrgProject = await CreateProjectAsync(world.Client, otherUser, otherOrg, Unique.Slug("checkout"));
        var otherOrgNode = Guid.CreateVersion7();
        await SeedNodeAsync(world.Database, otherOrgNode, otherOrg, otherOrgProject, "Payment");
        var otherOrgItem = await SeedDraftItemAsync(
            world, 0, "Other org item", org: otherOrg, project: otherOrgProject, node: otherOrgNode);

        // The generation names items of two foreign scopes as well; neither may be returned in its own project.
        var generation = await SeedGenerationAsync(world, [own, otherProjectItem, otherOrgItem]);

        var ownPage = await GetItemsAsync(world, $"?generation_id={generation:D}");
        ownPage.Status.ShouldBe(HttpStatusCode.OK);
        ItemIds(ownPage).ShouldBe([own]);

        var sameOrgOtherProject = await world.Client.SendAsync(
            HttpMethod.Get,
            $"/v1/projects/{otherProject}/authoring/checklist-items?generation_id={generation:D}",
            world.Admin);
        sameOrgOtherProject.Status.ShouldBe(HttpStatusCode.OK);
        ItemIds(sameOrgOtherProject).ShouldBeEmpty();

        var otherOrgAnswer = await world.Client.SendAsync(
            HttpMethod.Get,
            $"/v1/projects/{otherOrgProject}/authoring/checklist-items?generation_id={generation:D}",
            TenancyApiFactory.Resolved(user: otherUser, orgHeader: otherOrg));
        otherOrgAnswer.Status.ShouldBe(HttpStatusCode.OK);
        ItemIds(otherOrgAnswer).ShouldBeEmpty();
    }

    [Fact]
    public async Task GenerationFilter_KeysetPagesWithoutGapOrDuplicate()
    {
        await using var world = await StartAsync();
        var named = new List<Guid>();
        foreach (var position in new[] { 0, 1, 2, 3, 4, 5, 6 })
        {
            named.Add(await SeedDraftItemAsync(world, position, "Named " + position));
        }

        await SeedDraftItemAsync(world, 7, "Unnamed");
        var generation = await SeedGenerationAsync(world, named);

        var collected = await WalkGenerationAsync(world, generation, limit: 2);

        collected.ShouldBe(named);
        collected.Distinct().Count().ShouldBe(collected.Length);
    }

    [Fact]
    public async Task GenerationFilter_ItemBeyondTwoThousandDraftItems_IsReturned()
    {
        await using var world = await StartAsync();
        var late = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.checklist_item
                    (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
                select gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{world.Category:D}',
                       'Bulk ' || g, 'medium', 'draft', 'ai', g
                  from generate_series(0, 1999) g;

                insert into public.checklist_item
                    (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
                values ('{late:D}', '{world.Org:D}', '{world.Project:D}', '{world.Category:D}',
                        'Beyond two thousand', 'medium', 'draft', 'ai', 2000);
                """));

        var generation = await SeedGenerationAsync(world, [late]);

        var page = await GetItemsAsync(world, $"?generation_id={generation:D}&limit=50");
        page.Status.ShouldBe(HttpStatusCode.OK);
        ItemIds(page).ShouldBe([late]);
    }

    [Fact]
    public async Task GenerationFilter_RefusesMalformedOrEmptyValue()
    {
        await using var world = await StartAsync();
        var repeated = $"{Guid.CreateVersion7():D}&generation_id={Guid.CreateVersion7():D}";

        foreach (var query in new[] { "?generation_id=", "?generation_id=not-a-uuid", "?generation_id=" + repeated })
        {
            var answer = await GetItemsAsync(world, query);
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, query);
            answer.ErrorCode.ShouldBe("request_invalid");
            Details(answer).ShouldContain(detail => detail.Path == "/generation_id" && detail.Reason == "invalid");
        }
    }

    [Fact]
    public async Task GenerationFilter_QueryPlan_UsesPrimaryKeyLookups()
    {
        await using var world = await StartAsync();
        await _fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.checklist_item
                    (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
                select gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{world.Category:D}',
                       'Plan bulk ' || g, 'medium', 'draft', 'ai', g
                  from generate_series(0, 4999) g;

                insert into public.authoring_generation
                    (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
                     output_kind, output_schema_version, prompt_version, model_tier, model,
                     input_hash, cache_key, idempotency_key, request_hash)
                select gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', 'checklist', jsonb_build_array(),
                       jsonb_build_object(), jsonb_build_object(), jsonb_build_object(), 'checklist', 'v1', 'v1',
                       'small', 'test-model', 'sha256:' || repeat('a', 64), 'sha256:' || repeat('b', 64),
                       'plan-' || g, 'sha256:' || repeat('c', 64)
                  from generate_series(1, 2000) g;

                analyze public.checklist_item;
                analyze public.authoring_generation;
                """));

        var named = new List<Guid>();
        for (var position = 5000; position < 5005; position++)
        {
            named.Add(await SeedDraftItemAsync(world, position, "Plan named " + position));
        }

        var generation = await SeedGenerationAsync(world, named);
        await _fixture.ExecuteAsync(
            world.Database,
            "analyze public.checklist_item; analyze public.authoring_generation;");

        var plan = await ExplainGenerationPageAsync(world, generation);
        var nodes = AuthoringTimelineTests.PlanNodes(plan);

        nodes.IndexNames.ShouldContain(
            name => name == "checklist_item_pkey"
                || name == "checklist_item_org_id_key"
                || name == "checklist_item_project_id_key");
        nodes.IndexNames.ShouldContain(
            name => name == "authoring_generation_pkey"
                || name == "authoring_generation_org_id_key"
                || name == "authoring_generation_org_project_id_key");
        nodes.SequentialScanRelations.ShouldNotContain("checklist_item");
        nodes.SequentialScanRelations.ShouldNotContain("authoring_generation");
    }

    // ------------------------------------------------------------------ helpers

    private static Guid[] ItemIds(ApiAnswer answer) =>
        [.. answer.Body.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("item_id").GetGuid())];

    private static Task<ApiAnswer> GetItemsAsync(World world, string query) =>
        world.Client.SendAsync(HttpMethod.Get, world.Items + query, world.Admin);

    private static async Task<Guid[]> WalkGenerationAsync(World world, Guid generationId, int limit)
    {
        var ids = new List<Guid>();
        string? cursor = null;
        for (var page = 0; page < 20; page++)
        {
            var query = $"?generation_id={generationId:D}&limit={limit}"
                + (cursor is null ? string.Empty : $"&cursor={cursor}");
            var answer = await GetItemsAsync(world, query);
            answer.Status.ShouldBe(HttpStatusCode.OK);
            ids.AddRange(ItemIds(answer));

            var next = answer.Body.GetProperty("next_cursor");
            if (next.ValueKind == JsonValueKind.Null)
            {
                return [.. ids];
            }

            cursor = next.GetString();
        }

        throw new InvalidOperationException("the cursor chain did not terminate");
    }

    private async Task SeedNodeAsync(string database, Guid nodeId, Guid org, Guid project, string title)
    {
        await _fixture.ExecuteAsync(
            database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.feature_node (id, org_id, project_id, kind, title, position)
                values ('{nodeId:D}', '{org:D}', '{project:D}', 'category', '{title}', 0);
                """));
    }

    private async Task<Guid> SeedDraftItemAsync(
        World world,
        int position,
        string title,
        string priority = "medium",
        string state = "draft",
        Guid? org = null,
        Guid? project = null,
        Guid? node = null,
        bool deleted = false)
    {
        var id = Guid.CreateVersion7();
        var orgId = org ?? world.Org;
        var projectId = project ?? world.Project;
        var nodeId = node ?? world.Category;
        await _fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.checklist_item
                    (id, org_id, project_id, feature_node_id, title, priority, state, source, position, deleted_at)
                values ('{id:D}', '{orgId:D}', '{projectId:D}', '{nodeId:D}', '{title}', '{priority}', '{state}', 'ai',
                        {position}, {(deleted ? "now()" : "null")});
                """));
        return id;
    }

    private async Task<Guid> SeedGenerationAsync(World world, IReadOnlyCollection<Guid> itemIds)
    {
        var id = Guid.CreateVersion7();
        var key = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        await _fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.authoring_generation
                    (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
                     output_kind, output_schema_version, prompt_version, model_tier, model,
                     input_hash, cache_key, idempotency_key, request_hash)
                values ('{id:D}', '{world.Org:D}', '{world.Project:D}', 'checklist', jsonb_build_array(),
                        jsonb_build_object(), jsonb_build_object(), jsonb_build_object(), 'checklist', 'v1', 'v1',
                        'small', 'test-model',
                        'sha256:{new string('a', 64)}', 'sha256:{new string('b', 64)}', '{key}',
                        'sha256:{new string('c', 64)}');
                """));

        var refs = itemIds.Select(itemId => new
        {
            entity_kind = "checklist_item",
            entity_id = itemId.ToString("D", CultureInfo.InvariantCulture),
            version_id = Guid.Empty.ToString("D", CultureInfo.InvariantCulture),
            version_no = 1,
            state = "draft",
            priority_flagged = false,
        });
        var json = JsonSerializer.Serialize(refs).Replace("'", "''", StringComparison.Ordinal);
        await _fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"update public.authoring_generation set output_refs = '{json}'::jsonb where id = '{id:D}'"));
        return id;
    }

    private async Task<string> ExplainGenerationPageAsync(World world, Guid generationId)
    {
        await using var scope = await TenantScope.BeginAsync(
            _fixture.AppConnectionString(world.Database), world.Org, world.Project);
        return await scope.ScalarAsync<string>(
            "explain (format json) " + AuthoringChecklistReadSql.ListByGeneration,
            ("org_id", world.Org),
            ("project_id", world.Project),
            ("generation_id", generationId),
            ("node_id", DBNull.Value),
            ("state", DBNull.Value),
            ("priority", DBNull.Value),
            ("after_position", DBNull.Value),
            ("after_id", DBNull.Value),
            ("take", 51));
    }
}
