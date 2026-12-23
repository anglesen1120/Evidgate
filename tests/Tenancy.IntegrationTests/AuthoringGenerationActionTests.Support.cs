using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>The seeds, request builders and row reads the rebuild and translate tests share.</summary>
public sealed partial class AuthoringGenerationActionTests
{
    private const string ItemIds = "checklist_item_ids";
    private const string CaseIds = "manual_case_ids";

    /// <summary>One answer entry of a case: the item it sits under, its title, precondition, description and steps.</summary>
    private sealed record CaseSpec(
        Guid Item, string Title, string? Precondition, string? Description, params (string Action, string Expected)[] Steps);

    private static CaseSpec Case(
        Guid item, string title, string? precondition, string? description, params (string Action, string Expected)[] steps) =>
        new(item, title, precondition, description, steps);

    private static CaseSpec Case(Guid item, string title, params (string Action, string Expected)[] steps) =>
        new(item, title, null, null, steps);

    private static string GenerationsUrl(World world) => $"/v1/projects/{world.Project:D}/authoring/generations";

    private static string GenerationUrl(World world, Guid generationId) =>
        $"{GenerationsUrl(world)}/{generationId:D}";

    /// <summary>Seeds a world and a client, runs the body, and always disposes the host.</summary>
    private async Task WithWorldAsync(Func<World, HttpClient, Task> body, Action<SpyGateway>? configure = null)
    {
        await using var world = await SeedWorldAsync(configure);
        try
        {
            using var client = world.Api.CreateClient();
            await body(world, client);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    private static Dictionary<string, object?> ActionBody(
        string action,
        Guid profile,
        string list,
        IEnumerable<Guid> ids,
        string? targetLanguage = null,
        bool? confirmEdited = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["action"] = action,
            [list] = ids.ToArray(),
            ["role_profile_ref"] = new { profile_id = profile, version_no = 1, source = "seed" },
        };
        if (targetLanguage is not null)
        {
            body["target_language"] = targetLanguage;
        }

        if (confirmEdited is not null)
        {
            body["confirm_edited"] = confirmEdited;
        }

        return body;
    }

    private static Task<ApiAnswer> PostAsync(World world, HttpClient client, object body, string? key = null) =>
        client.SendAsync(HttpMethod.Post, GenerationsUrl(world), As(world), body, key ?? NewKey());

    private static Task<ApiAnswer> EstimateAsync(World world, HttpClient client, object body) =>
        client.SendAsync(HttpMethod.Post, GenerationsUrl(world) + "/estimate", As(world), body);

    private static Task<ApiAnswer> DetailAsync(World world, HttpClient client, Guid generationId) =>
        client.SendAsync(HttpMethod.Get, GenerationUrl(world, generationId), As(world));

    /// <summary>Creates a generation that must be accepted for queueing, and returns its id.</summary>
    private static async Task<Guid> QueueAsync(World world, HttpClient client, object body, string? key = null)
    {
        var created = await PostAsync(world, client, body, key);
        created.Status.ShouldBe(HttpStatusCode.Accepted, created.ErrorMessage);
        return created.Id("generation_id");
    }

    /// <summary>Creates a generation and runs the one handler its outbox task names.</summary>
    private async Task<Guid> RunActionAsync(World world, HttpClient client, object body)
    {
        var id = await QueueAsync(world, client, body);
        await RunHandlerAsync(world, id);
        return id;
    }

    /// <summary>Runs the registered handler for the task the create enqueued, with that row's own payload.</summary>
    private async Task RunHandlerAsync(World world, Guid generationId)
    {
        const string runTask = "authoring_generation_run";
        var payload = await Fixture.ScalarAsync<string>(
            world.Database,
            $"select payload::text from public.outbox where org_id = '{world.Org:D}' and task_type = '{runTask}' and aggregate_id = '{generationId:D}'");
        var invoker = world.Api.Services.GetServices<ITaskHandlerInvoker>().Single(handler => handler.TaskType == runTask);

        await invoker.InvokeWithoutScopeAsync(payload, world.Org, Token);
    }

    /// <summary>The refusal's path and reason of a 422, with the status checked.</summary>
    private static (string Path, string Reason) Refusal(ApiAnswer answer)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        var detail = answer.Body.GetProperty("error").GetProperty("details")[0];
        return (detail.GetProperty("path").GetString()!, detail.GetProperty("reason").GetString()!);
    }

    /// <summary>One line with the run's state, outcome, error code and whether the tenant was charged.</summary>
    private Task<string> RunRowAsync(World world, Guid generationId) =>
        Fixture.ScalarAsync<string>(
            world.Database,
            $"select concat_ws(' ', state, coalesce(outcome_code, '-'), coalesce(error ->> 'code', '-'), (coalesce(cost_micro, 0) > 0)::text) from public.authoring_generation where id = '{generationId:D}'");

    /// <summary>Everything the organization holds that a refused or failed request must leave as it was.</summary>
    private Task<string> FootprintAsync(World world) =>
        Fixture.ScalarAsync<string>(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                select concat_ws('|',
                  (select count(*) from public.authoring_generation where org_id = '{world.Org:D}'),
                  (select count(*) from public.outbox where org_id = '{world.Org:D}'),
                  (select count(*) from public.audit_log where org_id = '{world.Org:D}'),
                  (select count(*) from public.authoring_version where org_id = '{world.Org:D}'),
                  (select coalesce(string_agg(i::text, '~' order by i.id), '') from public.checklist_item i where i.org_id = '{world.Org:D}'),
                  (select coalesce(string_agg(c::text, '~' order by c.id), '') from public.manual_test_case c where c.org_id = '{world.Org:D}'))
                """));

    /// <summary>The named rows of one table as text, so an untouched row compares byte for byte.</summary>
    private Task<string> RowsAsync(World world, string table, params Guid[] ids) =>
        Fixture.ScalarAsync<string>(
            world.Database,
            $"select coalesce(string_agg(t::text, '~' order by t.id), '') from public.{table} t where t.id = any(array[{string.Join(',', ids.Select(id => $"'{id:D}'"))}]::uuid[])");

    /// <summary>Target ids in the order the run presents its records and expects the answer: ascending by id.</summary>
    private static Guid[] Ordered(params Guid[] ids) =>
        [.. ids.OrderBy(id => id.ToString("D"), StringComparer.Ordinal)];

    private Task<int> CountWhereAsync(World world, string table, string where) =>
        CountAsync(world, $"select count(*)::int from public.{table} where org_id = '{world.Org:D}' and {where}");

    private Task<int> VersionsAsync(World world, Guid entity, string changeKind, string? reason = null) =>
        CountWhereAsync(
            world,
            "authoring_version",
            $"entity_id = '{entity:D}' and change_kind = '{changeKind}'"
            + (reason is null ? string.Empty : $" and reason = '{reason}'"));

    /// <summary>The generation's output refs as the detail read answers them.</summary>
    private static async Task<JsonElement[]> OutputRefsAsync(World world, HttpClient client, Guid generationId)
    {
        var detail = await DetailAsync(world, client, generationId);
        detail.Status.ShouldBe(HttpStatusCode.OK);
        return [.. detail.Body.GetProperty("output_refs").EnumerateArray().Select(entry => entry.Clone())];
    }

    private async Task SeedLanguagesAsync(World world, params string[] languages)
    {
        var list = string.Join(',', languages.Select(language => $"'{language}'"));
        await Fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.project_ai_settings
                (id, org_id, project_id, version_no, languages, priority_criterion_critical, priority_criterion_high,
                 content_hash, author_membership_id)
            values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', 1, array[{list}],
                    'Money is wrong', 'A counter is wrong', '{NewHash()}', '{world.Membership:D}');
            """);
    }

    /// <summary>A model answer of checklist items in order; a null description leaves the member out.</summary>
    private static string ItemsAnswer(params (string Title, string? Description, string Priority)[] items) =>
        JsonSerializer.Serialize(new
        {
            items = items.Select(item => item.Description is null
                ? (object)new { title = item.Title, priority_evidence = item.Priority, requirement_refs = Array.Empty<string>() }
                : new { title = item.Title, description = item.Description, priority_evidence = item.Priority, requirement_refs = Array.Empty<string>() }),
        });

    private static string ItemsAnswer(params string[] titles) =>
        ItemsAnswer([.. titles.Select(title => (title, (string?)null, "medium"))]);

    /// <summary>A model answer of cases in order; a null member is left out of its entry.</summary>
    private static string CasesAnswer(params CaseSpec[] cases) =>
        JsonSerializer.Serialize(new
        {
            cases = cases.Select(spec => CaseEntry(spec)),
        });

    private static object CaseEntry(CaseSpec spec)
    {
        var steps = spec.Steps.Select((step, index) =>
            new { no = index + 1, action = step.Action, expected = step.Expected }).ToArray();
        var itemId = spec.Item.ToString("D", CultureInfo.InvariantCulture);
        return (spec.Precondition, spec.Description) switch
        {
            (not null, not null) => new
            {
                checklist_item_id = itemId,
                title = spec.Title,
                description = spec.Description,
                precondition = spec.Precondition,
                steps,
            },
            (not null, null) => new
            {
                checklist_item_id = itemId,
                title = spec.Title,
                precondition = spec.Precondition,
                steps,
            },
            (null, not null) => new
            {
                checklist_item_id = itemId,
                title = spec.Title,
                description = spec.Description,
                steps,
            },
            _ => new { checklist_item_id = itemId, title = spec.Title, steps },
        };
    }
}
