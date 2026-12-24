using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tasks.IntegrationTests;

/// <summary>The parse queue's turn order and the slot's return on every outcome.</summary>
public sealed partial class ParseQueueClaimTests
{
    [Fact]
    public async Task Claim_TenOrgs_TurnRound_WithDueOrderInsideOrg()
    {
        const int cap = 2;
        const int orgs = 10;
        const int rounds = 2;
        var database = await _fixture.CreateDatabaseAsync();
        var owner = _fixture.OwnerConnectionString(database);
        var orgIds = Enumerable.Range(0, orgs).Select(_ => Guid.CreateVersion7()).ToArray();
        var baseTime = DateTime.UtcNow.AddDays(-1);

        // Org 0's rows are the earliest due of all, so an order by due time only would take org 0 first, twice.
        for (var index = 0; index < orgs; index++)
        {
            await SeedRowsAsync(owner, ParseQueueSettings.QueueName, orgIds[index], 5, $"o{index}", baseTime.AddHours(index));
        }

        await using var host = TasksTestHost.Start(
            _fixture,
            database,
            services: services => services.AddSingleton(new ParseQueueSettings(cap)));

        var claims = new List<TaskClaim>();
        for (var pass = 0; pass < orgs * cap; pass++)
        {
            var batch = await host.Claimer.ClaimAsync(ParseQueueSettings.QueueName, ParseTypes, batchSize: 50, Token);
            batch.Count.ShouldBe(1, $"pass {pass}");
            claims.Add(batch[0]);
        }

        (await host.Claimer.ClaimAsync(ParseQueueSettings.QueueName, ParseTypes, batchSize: 50, Token))
            .ShouldBeEmpty("every org is at its cap, so no org is eligible");

        var order = claims.Select(claim => Array.IndexOf(orgIds, claim.OrgId!.Value)).ToArray();

        for (var round = 0; round < rounds; round++)
        {
            for (var index = 0; index < orgs; index++)
            {
                order[(round * orgs) + index].ShouldBe(index, $"round {round}, claim {index}");
            }
        }

        foreach (var orgIndex in Enumerable.Range(0, orgs))
        {
            var orgClaims = claims.Where(claim => claim.OrgId == orgIds[orgIndex]).ToArray();
            orgClaims.Length.ShouldBe(cap);
            orgClaims[0].AvailableAt.ShouldBeLessThan(orgClaims[1].AvailableAt, "due order inside one org");
        }

        // Bound: with N = 10 orgs holding due work and nothing finishing between claims, the next claim of a waiting
        // eligible org follows after at most N - 1 = 9 claims of others.
        foreach (var orgIndex in Enumerable.Range(0, orgs))
        {
            var positions = Enumerable.Range(0, order.Length).Where(position => order[position] == orgIndex).ToArray();
            positions.Length.ShouldBe(cap);
            (positions[1] - positions[0] - 1).ShouldBeLessThanOrEqualTo(orgs - 1);
        }
    }

    [Fact]
    public async Task Claim_OwnParsesFinishingJustBeforeItsTurn_DelayTheOrgByExactlyCapRoundsOfTheOthers()
    {
        const int cap = 2;
        const int others = 3;
        var database = await _fixture.CreateDatabaseAsync();
        var owner = _fixture.OwnerConnectionString(database);
        var waiting = Guid.CreateVersion7();
        var baseTime = DateTime.UtcNow.AddDays(-1);
        await SeedRowsAsync(owner, ParseQueueSettings.QueueName, waiting, cap + 1, "w", baseTime);
        for (var index = 0; index < others; index++)
        {
            await SeedRowsAsync(owner, ParseQueueSettings.QueueName, Guid.CreateVersion7(), 6, $"o{index}", baseTime.AddHours(1 + index));
        }

        await using var host = TasksTestHost.Start(
            _fixture,
            database,
            services: services => services.AddSingleton(new ParseQueueSettings(cap)));

        async Task<TaskClaim> ClaimOneAsync() =>
            (await host.Claimer.ClaimAsync(ParseQueueSettings.QueueName, ParseTypes, batchSize: 50, Token)).ShouldHaveSingleItem();

        async Task FinishAsync(TaskClaim claim) => await TaskSql.ExecuteAsync(
            owner, "update public.task set state = 'done', locked_until = null where id = @id", ("id", claim.Id));

        // The others finish at once, so the cap never takes them out of the order: only the turn decides.
        async Task ServeEveryOtherOnceAsync()
        {
            for (var index = 0; index < others; index++)
            {
                var claim = await ClaimOneAsync();
                claim.OrgId.ShouldNotBe(waiting);
                await FinishAsync(claim);
            }
        }

        // Bring the waiting org to its cap.
        var busy = new List<TaskClaim>();
        for (var parse = 0; parse < cap; parse++)
        {
            var claim = await ClaimOneAsync();
            claim.OrgId.ShouldBe(waiting);
            busy.Add(claim);
            await ServeEveryOtherOnceAsync();
        }

        // Each parse finishes when the org's turn has just come up: the worst case, C x (N-1) claims of others.
        foreach (var claim in busy)
        {
            await FinishAsync(claim);
            await ServeEveryOtherOnceAsync();
        }

        (await ClaimOneAsync()).OrgId.ShouldBe(waiting);
    }

    [Fact]
    public async Task Claim_MixedOutcomes_GiveTheSlotBack_NoLeakAfter200()
    {
        const int total = 200;
        var database = await _fixture.CreateDatabaseAsync();
        var owner = _fixture.OwnerConnectionString(database);
        var org = Guid.CreateVersion7();

        var seeded = await TaskSql.ExecuteAsync(
            owner,
            """
            insert into public.task
              (id, org_id, queue, task_type, payload, idempotency_key, state, attempts, max_attempts, available_at)
            select gen_random_uuid(),
                   @org_id,
                   'parse',
                   @task_type,
                   jsonb_build_object('mode', outcome.mode, 'key', 'k-' || g),
                   'k-' || g,
                   'queued',
                   0,
                   case when outcome.mode = 'dead' then 1 else 8 end,
                   @start + g * interval '1 millisecond'
              from generate_series(1, @count) as g
              cross join lateral (select case g % 4 when 0 then 'done' when 1 then 'defer' when 2 then 'retry' else 'dead' end as mode) outcome
            """,
            ("org_id", org),
            ("task_type", ParseOutcomeHandler.Type),
            ("count", total),
            ("start", DateTime.UtcNow.AddMinutes(-10)));
        seeded.ShouldBe(total);

        await using var host = TasksTestHost.Start(
            _fixture,
            database,
            services: services =>
            {
                services.AddSingleton(new ParseQueueSettings(1));
                services.AddTaskHandler<ParseOutcomePayload, ParseOutcomeHandler>();
            });

        for (var pass = 0; pass < total; pass++)
        {
            // One slot: every pass must find it free again, whatever the previous attempt's outcome was.
            (await host.Consumer.PollOnceAsync(ParseQueueSettings.QueueName, Token))
                .ShouldBe(1, $"pass {pass}: the previous outcome must have given the slot back");
            (await TaskSql.ScalarAsync<int>(
                owner,
                "select count(*)::int from public.task where queue = 'parse' and state = 'active'")).ShouldBe(0);
        }

        host.Recorder.TotalRuns.ShouldBe(total);
        host.Recorder.Runs.Values.ShouldAllBe(count => count == 1);
        (await CountStateAsync(owner, "done")).ShouldBe(50);
        (await CountStateAsync(owner, "retry")).ShouldBe(100, "deferred and retried rows both wait in retry");
        (await CountStateAsync(owner, "dead_letter")).ShouldBe(50);

        await SeedRowsAsync(owner, ParseQueueSettings.QueueName, org, 1, "after", DateTime.UtcNow.AddMinutes(-1));
        (await host.Consumer.PollOnceAsync(ParseQueueSettings.QueueName, Token)).ShouldBe(1, "the slot is really free");
    }

    [Fact]
    public async Task RunLoop_ImmediateRepoll_RunsTheNextParseRowWithoutThePollInterval()
    {
        var database = await _fixture.CreateDatabaseAsync();
        var owner = _fixture.OwnerConnectionString(database);
        var org = Guid.CreateVersion7();
        await SeedRowsAsync(owner, ParseQueueSettings.QueueName, org, 2, "loop", DateTime.UtcNow.AddMinutes(-1));

        await using var host = TasksTestHost.Start(
            _fixture,
            database,
            configuration: new Dictionary<string, string?>
            {
                [$"{TasksOptions.SectionName}:PollIntervalMilliseconds"] = "15000",
            },
            services: services => services.AddSingleton(new ParseQueueSettings(2)));

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var loop = host.Consumer.RunAsync(ParseQueueSettings.QueueName, 1, stop.Token);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (host.Recorder.TotalRuns < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, CancellationToken.None);
        }

        await stop.CancelAsync();
        await loop.WaitAsync(TimeSpan.FromSeconds(10), Token);

        host.Recorder.TotalRuns.ShouldBe(2, "the second row runs without waiting out the 15 s poll interval");
    }

    private static async Task<int> CountStateAsync(string owner, string state)
    {
        var count = await TaskSql.ScalarAsync<int>(
            owner,
            "select count(*)::int from public.task where queue = 'parse' and state = @state",
            ("state", state));

        return count;
    }
}

/// <summary>Payload of <see cref="ParseOutcomeHandler"/>: the outcome to produce and the run key to record.</summary>
public sealed record ParseOutcomePayload(string Mode, string Key);

/// <summary>Produces one of the four parse outcomes per attempt: done, deferred, retried, or dead-lettered.</summary>
public sealed class ParseOutcomeHandler : ITaskHandler<ParseOutcomePayload>
{
    /// <summary>The task type this handler claims.</summary>
    public const string Type = "test.parse-outcome";

    private readonly TaskRunRecorder _recorder;

    /// <summary>Creates the handler over the shared run recorder.</summary>
    public ParseOutcomeHandler(TaskRunRecorder recorder) => _recorder = recorder;

    /// <inheritdoc />
    public string TaskType => Type;

    /// <inheritdoc />
    public bool RequiresTenant => false;

    /// <inheritdoc />
    public ValueTask HandleAsync(ParseOutcomePayload payload, ITenantScope? scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        _recorder.RecordRun(payload.Key);

        return payload.Mode switch
        {
            "defer" => ValueTask.FromException(new TaskDeferredException(TimeSpan.FromHours(1))),
            "retry" => ValueTask.FromException(new TaskRetryException("transient", TimeSpan.FromHours(1))),
            "dead" => ValueTask.FromException(new InvalidOperationException("poison")),
            _ => ValueTask.CompletedTask,
        };
    }
}
