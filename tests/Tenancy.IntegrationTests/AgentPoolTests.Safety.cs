using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The races, the database grants and guards, and where capability text may not appear.</summary>
public sealed partial class AgentPoolTests
{
    [Fact]
    public async Task TwoChangesFromOneVersion_OneWins()
    {
        await using var world = await StartAsync();
        var existing = await CreateAsync(world, CreateBody("kept"));
        var url = world.Pool(existing.Id());

        var answers = await RoleProfileCalls.RaceAsync(
            () => PatchAsync(world, url, """{"concurrency_cap":4}""", "\"1\""),
            () => PatchAsync(world, url, """{"concurrency_cap":5}""", "\"1\""));

        answers.Select(answer => answer.Status).ShouldBe(
            [HttpStatusCode.OK, HttpStatusCode.PreconditionFailed], ignoreOrder: true);
        var winner = answers.Single(answer => answer.Status == HttpStatusCode.OK);
        var read = await GetAsync(world, url);
        read.ETag.ShouldBe("\"2\"");
        read.Body.GetProperty("concurrency_cap").GetInt32()
            .ShouldBe(winner.Body.GetProperty("concurrency_cap").GetInt32());
    }

    [Fact]
    public async Task TwoCreatesAtFortyNinePools_MakeFifty_AndOneIsRefused()
    {
        await using var world = await StartAsync();
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability)
            select gen_random_uuid(), '{world.Org:D}', 'seeded-' || n, 1, jsonb_build_object()
              from generate_series(1, 49) as n
            """);

        ApiAnswer[] answers;
        long waiting;

        // Both creates are held at their insert: a second one that counted without waiting for the first would see 49.
        await using (var holder = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database)))
        {
            await holder.ExecuteAsync("lock table public.agent_pool in share mode");
            var pid = await holder.ScalarAsync<int>("select pg_backend_pid()");
            var racing = RoleProfileCalls.RaceAsync(
                () => CreateAsync(world, CreateBody("left")),
                () => CreateAsync(world, CreateBody("right")));
            waiting = await WaitersAsync(world.Database, pid, expected: 2);
            await holder.CommitAsync();
            answers = await racing;
        }

        waiting.ShouldBe(2, "both creates must have been in flight together");
        answers.Count(answer => answer.Status == HttpStatusCode.Created).ShouldBe(1);
        var refused = answers.Single(answer => answer.Status != HttpStatusCode.Created);
        RoleProfileCalls.ShouldRefuse(refused, "/pool_key", "too_many_pools");
        (await PoolCountAsync(world)).ShouldBe(50);
    }

    [Fact]
    public async Task TheDatabase_DeletesNoPoolForTheApplication_AndRewritesNoKeyForAnyone()
    {
        await using var world = await StartAsync();
        (await CreateAsync(world, CreateBody("kept"))).Status.ShouldBe(HttpStatusCode.Created);

        foreach (var statement in new[]
        {
            "delete from public.agent_pool",
            "update public.agent_pool set pool_key = 'renamed'",
        })
        {
            await using var app = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);
            (await app.CaptureErrorAsync(statement)).SqlState.ShouldBe("42501", statement);
        }

        await using var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database));
        var guarded = await owner.CaptureErrorAsync(
            "update public.agent_pool set pool_key = 'renamed' where org_id = @org_id", ("org_id", world.Org));
        guarded.SqlState.ShouldBe("23514");
        guarded.MessageText.ShouldStartWith("agent_pool_immutable");
    }

    [Fact]
    public async Task CapabilityText_ReachesNoLogTraceMetricAuditRowOrErrorBody()
    {
        using var telemetry = new CapturedTelemetry();
        var configuration = new Dictionary<string, string?>(StringComparer.Ordinal) { ["Logging:LogLevel:Default"] = "Trace" };
        await using var world = await StartAsync(
            configuration, services => services.AddLogging(logging => logging.AddProvider(telemetry)));
        var canary = "canary-" + Guid.NewGuid().ToString("N");
        var marked = Capability(document =>
        {
            document["engine"] = new JsonObject { ["family"] = canary, ["version"] = canary };
            document["platforms"] = new JsonArray(canary);
            document["supports"]![canary] = true;
        });

        var created = await CreateAsync(world, CreateBody("marked", capability: marked));
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var url = world.Pool(created.Id());
        (await GetAsync(world, url)).Body.GetRawText().ShouldContain(canary);
        (await GetAsync(world, world.Pools)).Status.ShouldBe(HttpStatusCode.OK);
        var change = new JsonObject { ["capability"] = marked.DeepClone() }.ToJsonString();
        (await PatchAsync(world, url, change, "\"1\"")).Status.ShouldBe(HttpStatusCode.OK);

        var errors = new StringBuilder();
        var refusals = new[]
        {
            marked.DeepClone().AsObject(),
            marked.DeepClone().AsObject(),
            marked.DeepClone().AsObject(),
        };
        refusals[0]["protocol"]!["major"] = 2;
        refusals[1]["mode"] = "ingest_only";
        refusals[2]["platforms"] = canary;
        foreach (var refused in refusals)
        {
            var answer = await CreateAsync(world, CreateBody("refused", capability: refused));
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            errors.Append(answer.Body.GetRawText());
        }

        errors.Append((await CreateAsync(world, CreateBody("marked", capability: marked))).Body.GetRawText());
        errors.Append((await PatchAsync(world, url, change, "\"1\"")).Body.GetRawText());
        var audit = await _fixture.ScalarAsync<string>(
            world.Database,
            $"select json_agg(row_to_json(a))::text from public.audit_log a where a.org_id = '{world.Org:D}'");

        var captured = telemetry.Lines;
        captured.ShouldContain(line => line.StartsWith("log ", StringComparison.Ordinal));
        captured.ShouldContain(line => line.StartsWith("metric ", StringComparison.Ordinal));
        captured.ShouldContain(line => line.StartsWith("span ", StringComparison.Ordinal)
            && line.Contains("CreateAgentPoolCommand", StringComparison.Ordinal));
        captured.ShouldNotContain(line => line.Contains(canary, StringComparison.Ordinal));
        errors.ToString().ShouldNotContain(canary);
        audit.ShouldContain("agent_pool.create");
        audit.ShouldNotContain(canary);
    }

    /// <summary>How many sessions wait, directly or through another waiter, on <paramref name="holder"/>.</summary>
    private async Task<long> WaitersAsync(string database, int holder, long expected)
    {
        var sql = $"""
            with recursive waiting(pid) as (
                select pid from pg_catalog.pg_stat_activity where {holder} = any (pg_catalog.pg_blocking_pids(pid))
                union
                select a.pid from pg_catalog.pg_stat_activity a
                  join waiting w on w.pid = any (pg_catalog.pg_blocking_pids(a.pid))
            )
            select count(*) from waiting
            """;
        var clock = Stopwatch.StartNew();
        long count;
        while ((count = await _fixture.ScalarAsync<long>(database, sql)) < expected && clock.Elapsed < TimeSpan.FromSeconds(20))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
        }

        return count;
    }
}
