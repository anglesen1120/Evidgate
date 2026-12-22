using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The generation route surface over HTTP: create replay and refusals, detail ETag and timestamps, keyset list paging
/// and filters, and cancel queued versus terminal rows.
/// </summary>
public sealed partial class AuthoringChecklistGenerationTests
{
    private static readonly string[] RunStages = ["queued", "generate", "validate"];

    private static Dictionary<string, object?> GenerationBody(World world, string action = "checklist", string? note = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["action"] = action,
            ["intake_id"] = world.Intake,
            ["feature_node_id"] = world.Node,
            ["role_profile_ref"] = new { profile_id = world.Template, version_no = 1, source = "seed" },
        };
        if (note is not null)
        {
            body["run_note"] = note;
        }

        return body;
    }

    private static string ReasonOf(ApiAnswer answer) =>
        answer.Body.GetProperty("error").GetProperty("details")[0].GetProperty("reason").GetString()!;

    [Fact]
    public async Task Create_AnswersActionNotAvailableRunNoteUnsupportedAndReplaysByKey()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var url = $"/v1/projects/{world.Project:D}/authoring/generations";

            var otherAction = await client.SendAsync(
                HttpMethod.Post, url, As(world), GenerationBody(world, action: "test_case"), NewKey());
            otherAction.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            ReasonOf(otherAction).ShouldBe("action_not_available");

            var note = await client.SendAsync(
                HttpMethod.Post, url, As(world), GenerationBody(world, note: "extra"), NewKey());
            note.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            ReasonOf(note).ShouldBe("not_supported");

            (await GenerationsAsync(world)).ShouldBe(0);
            world.Spy.InvokeCalls.ShouldBe(0);

            var key = NewKey();
            var body = GenerationBody(world);
            var first = await client.SendAsync(HttpMethod.Post, url, As(world), body, key);
            first.Status.ShouldBe(HttpStatusCode.Accepted);
            var id = first.Id("generation_id");
            first.Text("state").ShouldBe("queued");
            first.Text("model_tier").ShouldBe("small");
            first.Body.GetProperty("cache_hit").GetBoolean().ShouldBeFalse();
            first.Body.GetProperty("credit_cost_micro").GetInt64().ShouldBe(1000);

            var replay = await client.SendAsync(HttpMethod.Post, url, As(world), body, key);
            replay.Status.ShouldBe(HttpStatusCode.Accepted);
            replay.Id("generation_id").ShouldBe(id);
            replay.Body.GetProperty("credit_cost_micro").GetInt64().ShouldBe(1000);

            var altered = await client.SendAsync(
                HttpMethod.Post, url, As(world), new
                {
                    action = "checklist",
                    intake_id = world.Intake,
                    role_profile_ref = new { profile_id = world.Template, version_no = 1, source = "seed" },
                }, key);
            altered.Status.ShouldBe(HttpStatusCode.Conflict);
            (await GenerationsAsync(world)).ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Detail_ServesETagTimestampsAndProgressStage()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var id = await CreateAsync(world, client);

            var queued = await DetailAsync(world, client, id);
            queued.Status.ShouldBe(HttpStatusCode.OK);
            queued.Body.GetProperty("version").GetInt32().ShouldBe(1);
            queued.ETag.ShouldBe("\"1\"");
            queued.Text("state").ShouldBe("queued");
            queued.Body.GetProperty("progress").GetProperty("stage").GetString().ShouldBe("queued");
            queued.Body.GetProperty("progress").EnumerateObject().Select(property => property.Name).Order()
                .ShouldBe(["eta_class", "stage"]);
            queued.Body.GetProperty("started_at").ValueKind.ShouldBe(JsonValueKind.Null);
            queued.Body.GetProperty("finished_at").ValueKind.ShouldBe(JsonValueKind.Null);
            queued.Body.GetProperty("output_refs").GetArrayLength().ShouldBe(0);
            queued.Body.GetProperty("accepted_refs").GetArrayLength().ShouldBe(0);

            await RunAsync(world, id);
            var settled = await DetailAsync(world, client, id);
            settled.Status.ShouldBe(HttpStatusCode.OK);
            settled.Text("state").ShouldBe("succeeded");
            var version = settled.Body.GetProperty("version").GetInt32();
            version.ShouldBeGreaterThan(1);
            settled.ETag.ShouldBe($"\"{version}\"");
            settled.Body.GetProperty("started_at").ValueKind.ShouldBe(JsonValueKind.String);
            settled.Body.GetProperty("finished_at").ValueKind.ShouldBe(JsonValueKind.String);
            settled.Body.GetProperty("ai_run_id").GetGuid().ShouldBe(id);
            var stage = settled.Body.GetProperty("progress").GetProperty("stage").GetString();
            RunStages.ShouldContain(stage);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task List_PagesWithFiltersAndStableKeyset()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var first = await CreateAsync(world, client);
            var second = await CreateAsync(world, client);
            await RunAsync(world, second);
            var url = $"/v1/projects/{world.Project:D}/authoring/generations";

            var page = await client.SendAsync(HttpMethod.Get, url + "?limit=1", As(world));
            page.Status.ShouldBe(HttpStatusCode.OK);
            page.Body.GetProperty("items").GetArrayLength().ShouldBe(1);
            page.Body.GetProperty("items")[0].GetProperty("generation_id").GetGuid().ShouldBe(second);
            var cursor = page.Body.GetProperty("next_cursor").GetString();
            cursor.ShouldNotBeNullOrWhiteSpace();

            var next = await client.SendAsync(HttpMethod.Get, url + $"?limit=1&cursor={cursor}", As(world));
            next.Status.ShouldBe(HttpStatusCode.OK);
            next.Body.GetProperty("items")[0].GetProperty("generation_id").GetGuid().ShouldBe(first);
            next.Body.GetProperty("next_cursor").ValueKind.ShouldBe(JsonValueKind.Null);

            var queued = await client.SendAsync(HttpMethod.Get, url + "?state=queued", As(world));
            queued.Body.GetProperty("items").GetArrayLength().ShouldBe(1);
            queued.Body.GetProperty("items")[0].GetProperty("generation_id").GetGuid().ShouldBe(first);

            var widest = await client.SendAsync(HttpMethod.Get, url + "?limit=100", As(world));
            widest.Status.ShouldBe(HttpStatusCode.OK);

            var bad = await client.SendAsync(HttpMethod.Get, url + "?limit=101", As(world));
            bad.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Cancel_QueuedMarksCanceledAtZeroAndTerminalIsNoOp()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var queuedId = await CreateAsync(world, client);
            var canceled = await client.SendAsync(
                HttpMethod.Post, GenerationUrl(world, queuedId) + "/cancel", As(world), new { }, NewKey());
            canceled.Status.ShouldBe(HttpStatusCode.OK);
            canceled.Text("state").ShouldBe("canceled");
            canceled.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
            // The task is still in the queue: delivering it after the cancel must send nothing.
            await RunHandlerAsync(world, queuedId);
            world.Spy.InvokeCalls.ShouldBe(0);
            (await CountAsync(
                world,
                $"select count(*)::int from public.authoring_generation where id = '{queuedId:D}' and state = 'canceled' and outcome_code = 'canceled' and cost_micro = 0 and finished_at is not null")).ShouldBe(1);
            (await CountAsync(
                world,
                $"select count(*)::int from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.generation.cancel'")).ShouldBe(1);

            var repeat = await client.SendAsync(
                HttpMethod.Post, GenerationUrl(world, queuedId) + "/cancel", As(world), new { }, NewKey());
            repeat.Status.ShouldBe(HttpStatusCode.OK);
            repeat.Body.GetProperty("changed").GetBoolean().ShouldBeFalse();
            (await CountAsync(
                world,
                $"select count(*)::int from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.generation.cancel'")).ShouldBe(1);

            var finishedId = await CreateAsync(world, client);
            await RunAsync(world, finishedId);
            var terminal = await client.SendAsync(
                HttpMethod.Post, GenerationUrl(world, finishedId) + "/cancel", As(world), new { }, NewKey());
            terminal.Status.ShouldBe(HttpStatusCode.OK);
            terminal.Text("state").ShouldBe("succeeded");
            terminal.Body.GetProperty("changed").GetBoolean().ShouldBeFalse();
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }
}
