using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Shouldly;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>Row seeds, HTTP edits and ledger helpers for the generation action tests.</summary>
public sealed partial class AuthoringGenerationActionTests
{
    private static string Lit(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static string NewCaseCode()
    {
        var token = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var prefix = "T" + token[..5].ToUpperInvariant();
        var digits = Convert.ToUInt32(token[..8], 16) % 1_000_000_000;
        return prefix + "-" + digits.ToString("D9", CultureInfo.InvariantCulture);
    }

    private async Task<Guid> SeedDraftItemAsync(
        World world,
        string title,
        string priority = "medium",
        string state = "draft",
        string source = "ai",
        Guid? project = null,
        Guid? node = null,
        bool deleted = false,
        string? description = null)
    {
        var id = Guid.CreateVersion7();
        var projectId = project ?? world.Project;
        var nodeId = node ?? world.Node;
        var descriptionSql = description is null ? "null" : $"'{Lit(description)}'";
        var deletedSql = deleted ? "now()" : "null";
        await Fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.checklist_item
                    (id, org_id, project_id, feature_node_id, title, description, priority, state, source, position, deleted_at)
                select '{id:D}', '{world.Org:D}', '{projectId:D}', '{nodeId:D}', '{Lit(title)}', {descriptionSql},
                       '{priority}', '{state}', '{source}',
                       coalesce((select max(position) + 1
                                   from public.checklist_item
                                  where org_id = '{world.Org:D}' and project_id = '{projectId:D}'
                                    and feature_node_id = '{nodeId:D}' and deleted_at is null), 0),
                       {deletedSql};

                insert into public.authoring_version
                    (id, org_id, project_id, entity_kind, entity_id, version_no, batch_id, change_kind,
                     content, content_hash, source)
                values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{projectId:D}', 'checklist_item', '{id:D}',
                        1, '{Guid.CreateVersion7():D}', 'create', jsonb_build_object('state', '{state}'),
                        'sha256:' || repeat('a', 64), '{source}');
                """));
        return id;
    }

    private async Task<Guid> SeedCaseAsync(
        World world,
        Guid itemId,
        string title = "Case",
        string priority = "medium",
        string state = "draft",
        string source = "ai",
        Guid? project = null,
        bool deleted = false,
        string? description = null,
        string? precondition = null,
        string? stepsJson = null)
    {
        var id = Guid.CreateVersion7();
        var projectId = project ?? world.Project;
        var descriptionSql = description is null ? "null" : $"'{Lit(description)}'";
        var preconditionSql = precondition is null ? "null" : $"'{Lit(precondition)}'";
        var deletedSql = deleted ? "now()" : "null";
        var steps = stepsJson ?? """{"steps":[{"no":1,"action":"Open cart","expected":"Cart opens"}]}""";
        await Fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                insert into public.manual_test_case
                    (id, org_id, project_id, checklist_item_id, code, title, description, precondition, steps,
                     priority, state, source, deleted_at)
                values ('{id:D}', '{world.Org:D}', '{projectId:D}', '{itemId:D}', '{NewCaseCode()}',
                        '{Lit(title)}', {descriptionSql}, {preconditionSql}, '{Lit(steps)}'::jsonb,
                        '{priority}', '{state}', '{source}', {deletedSql});

                insert into public.authoring_version
                    (id, org_id, project_id, entity_kind, entity_id, version_no, batch_id, change_kind,
                     content, content_hash, source)
                values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{projectId:D}', 'manual_test_case', '{id:D}',
                        1, '{Guid.CreateVersion7():D}', 'create', jsonb_build_object('state', '{state}'),
                        'sha256:' || repeat('a', 64), '{source}');
                """));
        return id;
    }

    private async Task<(Guid Generation, Guid Draft)> SeedChecklistDraftAsync(
        World world,
        HttpClient client,
        string title = "Original draft")
    {
        world.Spy.Content = ItemsAnswer(title);
        var generation = await QueueAsync(world, client, GenerationBody(world));
        await RunHandlerAsync(world, generation);
        var detail = await DetailAsync(world, client, generation);
        detail.Status.ShouldBe(HttpStatusCode.OK);
        detail.Text("state").ShouldBe("succeeded", detail.ErrorMessage);
        var draft = detail.Body.GetProperty("output_refs")[0].GetProperty("entity_id").GetGuid();
        return (generation, draft);
    }

    private static async Task AcceptDraftAsync(
        World world,
        HttpClient client,
        Guid generationId,
        string entityKind,
        Guid entityId)
    {
        var detail = await DetailAsync(world, client, generationId);
        detail.Status.ShouldBe(HttpStatusCode.OK);
        var generationVersion = detail.Body.GetProperty("version").GetInt32();
        var refs = detail.Body.GetProperty("output_refs").EnumerateArray()
            .Where(entry => entry.GetProperty("entity_id").GetGuid() == entityId)
            .Select(entry => new
            {
                entity_kind = entityKind,
                entity_id = entityId,
                version_no = entry.GetProperty("version_no").GetInt32(),
            })
            .ToArray();
        refs.ShouldNotBeEmpty();
        var answer = await client.SendAsync(
            HttpMethod.Post,
            GenerationUrl(world, generationId) + "/accept",
            As(world),
            new { refs },
            NewKey(),
            $"\"{generationVersion}\"");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
    }

    private static async Task EditItemAsync(World world, HttpClient client, Guid itemId, string title)
    {
        var answer = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/projects/{world.Project:D}/authoring/checklist-items/{itemId:D}",
            As(world),
            new { title },
            NewKey(),
            "\"1\"");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
    }

    private static async Task EditCaseAsync(World world, HttpClient client, Guid caseId, string title)
    {
        var answer = await client.SendAsync(
            HttpMethod.Patch,
            $"/v1/projects/{world.Project:D}/authoring/manual-cases/{caseId:D}",
            As(world),
            new { title },
            NewKey(),
            "\"1\"");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
    }

    private async Task RestoreItemsAsync(World world, Guid oldId, Guid replacement, string snapshot)
    {
        await Fixture.ExecuteAsync(
            world.Database,
            $"""
            delete from public.checklist_item
             where org_id = '{world.Org:D}' and id in ('{oldId:D}', '{replacement:D}');
            insert into public.checklist_item
            select * from jsonb_populate_record(null::public.checklist_item, '{Lit(snapshot)}'::jsonb);
            """);
    }

    private Task<string> GenerationFactsAsync(World world, Guid generationId) =>
        Fixture.ScalarAsync<string>(
            world.Database,
            $"select concat_ws('|', state, coalesce(outcome_code, ''), coalesce(error ->> 'code', ''), coalesce(cost_micro::text, '')) "
            + $"from public.authoring_generation where id = '{generationId:D}'");

    private Task<int> CacheRowsAsync(World world, string action) =>
        CountWhereAsync(world, "authoring_generation_cache", $"action = '{action}'");

    private async Task SeedCreditAccountAsync(World world)
    {
        await using var owner = await TenantScope.BeginAsync(Fixture.OwnerConnectionString(world.Database));
        await owner.ExecuteAsync(
            $"""
            insert into public.ai_credit_account
                (id, org_id, balance_micro, reserved_micro, period_cap_micro, period_start, period_spent_micro)
            values ('{Guid.CreateVersion7():D}', '{world.Org:D}', 1000000, 0, null,
                    date_trunc('month', now() at time zone 'utc')::date, 700);
            """);
        await owner.CommitAsync();
    }

    private static async Task<JsonElement[]> GetUsageByActionAsync(World world, HttpClient client)
    {
        var answer = await client.SendAsync(
            HttpMethod.Get,
            $"/v1/orgs/{world.Org:D}/ai-credit",
            As(world));
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        return [.. answer.Body.GetProperty("usage_by_action").EnumerateArray().Select(entry => entry.Clone())];
    }

    private static JsonElement UsageOf(JsonElement[] actions, string action) =>
        actions.Single(entry => entry.GetProperty("action").GetString() == action);
}
