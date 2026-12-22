using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The generation routes under scope refusals, a cancel over HTTP while the provider call is open, the waiting class
/// of two live runs and keyset paging over equal timestamps.
/// </summary>
public sealed partial class AuthoringChecklistGenerationTests
{
    private static string? WaitingClass(ApiAnswer detail) =>
        detail.Body.GetProperty("progress").TryGetProperty("eta_class", out var eta) ? eta.GetString() : null;

    private static string Stage(ApiAnswer detail) =>
        detail.Body.GetProperty("progress").GetProperty("stage").GetString()!;

    /// <summary>Runs the handler the registry resolves for the task the create enqueued, with that row's own payload.</summary>
    private async Task RunHandlerAsync(World world, Guid generationId)
    {
        const string runTask = "authoring_generation_run";
        var payload = await fixture.ScalarAsync<string>(
            world.Database,
            $"select payload::text from public.outbox where org_id = '{world.Org:D}' and task_type = '{runTask}' and aggregate_id = '{generationId:D}'");
        var registry = world.Api.Services.GetRequiredService<ITaskHandlerRegistry>();

        registry.TryGet(runTask, out var invoker).ShouldBeTrue();
        invoker!.OpensOwnTransactions.ShouldBeTrue();
        await invoker.InvokeWithoutScopeAsync(payload, world.Org, Token);
    }

    [Fact]
    public async Task Create_OutboxTask_RunsThroughTheRegisteredHandlerToSucceeded()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var id = await CreateAsync(world, client);

            await RunHandlerAsync(world, id);

            var done = await DetailAsync(world, client, id);
            done.Text("state").ShouldBe("succeeded");
            done.Body.GetProperty("output_refs").GetArrayLength().ShouldBe(2);
            world.Spy.InvokeCalls.ShouldBe(1);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Scope_RefusesSiblingCallersAndHidesSiblingGenerations()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var (id, detail) = await StartAndRunAsync(world, client);
            var version = detail.GetProperty("version").GetInt32();
            var body = RefsBody(Drafts(detail));
            var sibling = Guid.CreateVersion7();
            await fixture.ExecuteAsync(
                world.Database,
                $"insert into public.project (id, org_id, name, slug) values ('{sibling:D}', '{world.Org:D}', 'S', '{Unique.Slug("sibling")}')");
            var narrowed = TenancyApiFactory.Caller(org: world.Org, user: world.User, project: sibling);
            var list = $"/v1/projects/{world.Project:D}/authoring/generations";
            var one = GenerationUrl(world, id);

            ApiAnswer[] mismatches =
            [
                await client.SendAsync(HttpMethod.Get, list, narrowed),
                await client.SendAsync(HttpMethod.Get, one, narrowed),
                await client.SendAsync(HttpMethod.Post, list, narrowed, GenerationBody(world), NewKey()),
                await client.SendAsync(HttpMethod.Post, one + "/cancel", narrowed, new { }, NewKey()),
                await client.SendAsync(HttpMethod.Post, one + "/accept", narrowed, body, NewKey(), $"\"{version}\""),
            ];
            foreach (var mismatch in mismatches)
            {
                mismatch.Status.ShouldBe(HttpStatusCode.Forbidden);
                mismatch.ErrorCode.ShouldBe("project_scope_mismatch");
            }

            var foreignList = $"/v1/projects/{sibling:D}/authoring/generations";
            var foreign = $"{foreignList}/{id:D}";
            (await client.SendAsync(HttpMethod.Get, foreign, As(world))).Status.ShouldBe(HttpStatusCode.NotFound);
            (await client.SendAsync(HttpMethod.Post, foreign + "/cancel", As(world), new { }, NewKey()))
                .Status.ShouldBe(HttpStatusCode.NotFound);
            (await client.SendAsync(HttpMethod.Post, foreign + "/accept", As(world), body, NewKey(), $"\"{version}\""))
                .Status.ShouldBe(HttpStatusCode.NotFound);
            (await client.SendAsync(HttpMethod.Get, foreignList, As(world)))
                .Body.GetProperty("items").GetArrayLength().ShouldBe(0);
            (await GenerationsAsync(world)).ShouldBe(1);
            (await AcceptAuditsAsync(world)).ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Cancel_RunningOverHttp_DiscardsTheResultOnceAndKeepsTheCost()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var id = await CreateAsync(world, client);
            var cancelUrl = GenerationUrl(world, id) + "/cancel";
            var key = NewKey();
            ApiAnswer? running = null;
            ApiAnswer? canceled = null;
            ApiAnswer? during = null;
            world.Spy.OnInvoke = async _ =>
            {
                running = await DetailAsync(world, client, id);
                canceled = await client.SendAsync(HttpMethod.Post, cancelUrl, As(world), new { }, key);
                during = await DetailAsync(world, client, id);
            };

            await RunAsync(world, id);

            Stage(running!).ShouldBe("generate");
            canceled!.Status.ShouldBe(HttpStatusCode.OK);
            canceled.Text("state").ShouldBe("canceled");
            canceled.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
            during!.Text("state").ShouldBe("canceled");
            during.Body.GetProperty("cost_micro").ValueKind.ShouldBe(JsonValueKind.Null);
            during.Body.GetProperty("started_at").ValueKind.ShouldBe(JsonValueKind.String);
            during.Body.GetProperty("finished_at").ValueKind.ShouldBe(JsonValueKind.String);

            (await ItemsAsync(world)).ShouldBe(0);
            (await CountAsync(
                world,
                $"select count(*)::int from public.authoring_generation where id = '{id:D}' and state = 'canceled' and ai_run_id = id and cost_micro = 500")).ShouldBe(1);
            (await AuditAsync(world)).ShouldBe(1);
            (await CountAsync(
                world,
                $"select count(*)::int from public.audit_log where org_id = '{world.Org:D}' and action = 'authoring.generation.cancel' "
                + $"and object_type = 'authoring_generation' and object_id = '{id:D}' and project_id = '{world.Project:D}' "
                + "and metadata ->> 'state' = 'canceled'")).ShouldBe(1);

            var replay = await client.SendAsync(HttpMethod.Post, cancelUrl, As(world), new { }, key);
            replay.Status.ShouldBe(HttpStatusCode.OK);
            replay.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
            var repeat = await client.SendAsync(HttpMethod.Post, cancelUrl, As(world), new { }, NewKey());
            repeat.Body.GetProperty("changed").GetBoolean().ShouldBeFalse();
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Detail_ReportsWaitingClassWhileLiveAndValidateStageWhenDone()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            var first = await CreateAsync(world, client);
            var second = await CreateAsync(world, client);

            var ahead = await DetailAsync(world, client, first);
            WaitingClass(ahead).ShouldBe("short");
            ahead.Body.GetProperty("created_at").ValueKind.ShouldBe(JsonValueKind.String);
            WaitingClass(await DetailAsync(world, client, second)).ShouldBe("long");

            await RunAsync(world, first);
            var done = await DetailAsync(world, client, first);
            Stage(done).ShouldBe("validate");
            WaitingClass(done).ShouldBeNull();
            WaitingClass(await DetailAsync(world, client, second)).ShouldBe("short");
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task List_EqualTimestampsPageByIdAndBoundsAreHalfOpen()
    {
        await using var world = await SeedWorldAsync();
        try
        {
            using var client = world.Api.CreateClient();
            string[] ids =
            [
                (await CreateAsync(world, client)).ToString("D"),
                (await CreateAsync(world, client)).ToString("D"),
                (await CreateAsync(world, client)).ToString("D"),
            ];
            const string Instant = "2026-01-02T03:04:05Z";
            await fixture.ExecuteAsync(
                world.Database,
                "begin; set local session_replication_role = replica; "
                + $"update public.authoring_generation set created_at = '{Instant}' where org_id = '{world.Org:D}'; commit;");
            var url = $"/v1/projects/{world.Project:D}/authoring/generations";

            var seen = new List<string>();
            var query = "?limit=1";
            for (var page = 0; page < ids.Length; page++)
            {
                var answer = await client.SendAsync(HttpMethod.Get, url + query, As(world));
                seen.Add(answer.Body.GetProperty("items")[0].GetProperty("generation_id").GetString()!);
                query = $"?limit=1&cursor={answer.Body.GetProperty("next_cursor").GetString()}";
            }

            seen.ShouldBe(ids.OrderByDescending(id => id, StringComparer.Ordinal));

            var from = await client.SendAsync(HttpMethod.Get, url + $"?from={Instant}&action=checklist", As(world));
            from.Body.GetProperty("items").GetArrayLength().ShouldBe(3);
            var to = await client.SendAsync(HttpMethod.Get, url + $"?to={Instant}", As(world));
            to.Status.ShouldBe(HttpStatusCode.OK);
            to.Body.GetProperty("items").GetArrayLength().ShouldBe(0);
        }
        finally
        {
            await world.Api.DisposeAsync();
        }
    }
}
