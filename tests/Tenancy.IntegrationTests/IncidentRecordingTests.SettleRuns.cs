using System.Collections.Concurrent;
using Evidgate.Modules.Healing.Application;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

// The task handler over whole databases: one election, crash safety between batches, paging over organisations and
// runs, a refused run that is logged while other runs settle, and any other failure failing the fire.
public sealed partial class IncidentRecordingTests
{
    private sealed record CrashScenario(DedicatedDatabase Owned, World World, Guid Complete, Guid[] Pending, Guid Poison);

    [Fact]
    public async Task Handler_TwoConcurrentFires_SettleEachIncidentOnce()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 6);
        await using var _ = world;
        var recorded = await RecordFailedRunAsync(world, 6);
        foreach (var incident in recorded.Incidents)
        {
            (await CaptureAsync(world, incident)).ShouldBe(1);
        }

        await SetIncompleteWindowAsync(world, open: false);

        await Task.WhenAll(
            Task.Run(() => FireSettleAsync(world), Ct),
            Task.Run(() => FireSettleAsync(world), Ct));

        foreach (var incident in recorded.Incidents)
        {
            (await IncidentTextAsync(world, incident, "context_state")).ShouldBe("partial");
            (await IncidentSettleAuditsAsync(world, incident)).ShouldBe(1);
        }

        (await SettleAuditsAsync(world)).ShouldBe(recorded.Incidents.Length);
    }

    [Fact]
    public async Task Handler_FailureAfterFirstBatch_LosesNothing_AndSecondFireFinishesWithoutRepeating()
    {
        var scenario = await SeedCrashScenarioAsync();
        await using var owned = scenario.Owned;
        await using var world = scenario.World;
        var limits = new IncidentContextSettleLimits(Organizations: 1, Runs: 1, Incidents: 1);

        var sink = new EventLogSink();
        await FireSettleAsync(world, limits, logger: sink);

        sink.Entries.Count(entry => entry.Id.Id == 8653).ShouldBe(1, "the batch that failed is logged");
        (await IncidentTextAsync(world, scenario.Complete, "context_state")).ShouldBe("complete");
        var settledAt = await IncidentTextAsync(world, scenario.Complete, "context_settled_at");
        settledAt.ShouldNotBeNull();
        (await IncidentSettleAuditsAsync(world, scenario.Complete)).ShouldBe(1);
        foreach (var pending in scenario.Pending)
        {
            (await IncidentTextAsync(world, pending, "context_state")).ShouldBe("pending");
        }

        (await SettleAuditsAsync(world)).ShouldBe(1);

        await fixture.ExecuteAsync(world.Database, $"delete from public.artifact where id = '{scenario.Poison:D}'");
        await FireSettleAsync(world, limits);

        foreach (var pending in scenario.Pending)
        {
            (await IncidentTextAsync(world, pending, "context_state")).ShouldBe("partial");
            (await IncidentSettleAuditsAsync(world, pending)).ShouldBe(1);
        }

        (await IncidentTextAsync(world, scenario.Complete, "context_settled_at")).ShouldBe(settledAt);
        (await IncidentSettleAuditsAsync(world, scenario.Complete)).ShouldBe(1);
        (await SettleAuditsAsync(world)).ShouldBe(3);
    }

    [Fact]
    public async Task Handler_RefusedRun_IsLogged_CompletesTheFire_AndDoesNotBlockAnotherRun()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var poisonRun = await StartDedicatedAsync(dedicated.Name, 2);
        await using var _ = poisonRun;
        var poisonIncident = await SeedCapturedForRunsAsync(poisonRun);
        var attemptP0 = await fixture.ScalarAsync<Guid>(
            poisonRun.Database, $"select attempt_id from public.incident where id = '{poisonIncident:D}'");
        await AttemptAsync(poisonRun, 1, 1, "failed");
        await SeedArtifactAsync(
            poisonRun, poisonRun.Org, poisonRun.Project, poisonRun.Plan.Executions[1].ExecutionKey, 1, attemptP0,
            "dom_snapshot", "ready");

        var good = await SiblingRunAsync(poisonRun);
        var goodIncident = await SeedCapturedForRunsAsync(good);
        await SetIncompleteWindowAsync(poisonRun, open: false, runId: poisonRun.Plan.RunId);
        await SetIncompleteWindowAsync(good, open: false);

        var sink = new EventLogSink();
        // The fire completes: a thrown one would be retried by the queue for a run it can never close.
        await FireSettleAsync(poisonRun, logger: sink);

        (await IncidentTextAsync(poisonRun, goodIncident, "context_state")).ShouldBe("partial");
        (await IncidentTextAsync(poisonRun, goodIncident, "context_settled_at")).ShouldNotBeNull();
        (await IncidentTextAsync(poisonRun, poisonIncident, "context_state")).ShouldBe("pending");
        (await IncidentTextAsync(poisonRun, poisonIncident, "context_settled_at")).ShouldBeNull();
        (await IncidentSettleAuditsAsync(poisonRun, goodIncident)).ShouldBe(1);
        (await IncidentSettleAuditsAsync(poisonRun, poisonIncident)).ShouldBe(0);

        var failed = sink.Entries.Where(entry => entry.Id.Id == 8653).ToArray();
        failed.Length.ShouldBe(1, "the refused run is logged with event 8653");
        failed[0].Message.ShouldContain("Incident context settle failed for organisation");
        (failed[0].State ?? string.Empty).ShouldContain("Run=" + poisonRun.Plan.RunId.ToString("D"));
    }

    [Fact]
    public async Task Handler_SmallPages_LooksPastOpenRuns_AndReachesTheDueRun()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 1);
        await using var _ = world;
        var openIds = new[]
        {
            Guid.Parse("00000000-0000-7000-8000-000000000001"),
            Guid.Parse("00000000-0000-7000-8000-000000000002"),
            Guid.Parse("00000000-0000-7000-8000-000000000003"),
        };
        var openIncidents = new Guid[openIds.Length];
        for (var i = 0; i < openIds.Length; i++)
        {
            await SeedRunWithRunIdAsync(world, openIds[i]);
            var runWorld = world with { Plan = world.Plan with { RunId = openIds[i] } };
            openIncidents[i] = await SeedCapturedForRunsAsync(runWorld);
            await SetIncompleteWindowAsync(runWorld, open: true, runId: openIds[i]);
        }

        var dueId = Guid.Parse("00000000-0000-7000-8000-000000000010");
        await SeedRunWithRunIdAsync(world, dueId);
        var dueWorld = world with { Plan = world.Plan with { RunId = dueId } };
        var dueIncident = await SeedCapturedForRunsAsync(dueWorld);
        await SetIncompleteWindowAsync(dueWorld, open: false, runId: dueId);

        await FireSettleAsync(world, new IncidentContextSettleLimits(Organizations: 1, Runs: 1, Incidents: 1));

        (await IncidentTextAsync(world, dueIncident, "context_state")).ShouldBe("partial");
        (await IncidentTextAsync(world, dueIncident, "context_settled_at")).ShouldNotBeNull();
        foreach (var open in openIncidents)
        {
            (await IncidentTextAsync(world, open, "context_state")).ShouldBe("pending");
        }
    }

    [Fact]
    public async Task Handler_SmallOrganisationPage_ReachesEveryOrganisation()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 1);
        await using var _ = world;
        var first = await SeedCapturedForRunsAsync(world);
        var secondWorld = await AddSecondOrgAsync(world);
        var second = await SeedCapturedForRunsAsync(secondWorld);
        await SetIncompleteWindowAsync(world, open: false);
        await SetIncompleteWindowAsync(secondWorld, open: false);

        await FireSettleAsync(world, new IncidentContextSettleLimits(Organizations: 1, Runs: 1, Incidents: 1));

        (await IncidentTextAsync(world, first, "context_state")).ShouldBe("partial");
        (await IncidentTextAsync(secondWorld, second, "context_state")).ShouldBe("partial");
        (await IncidentSettleAuditsAsync(world, first)).ShouldBe(1);
        (await IncidentSettleAuditsAsync(secondWorld, second)).ShouldBe(1);
    }

    [Fact]
    public async Task Handler_UnexpectedFailure_FailsTheFire()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 1);
        await using var _ = world;
        var incident = await SeedCapturedForRunsAsync(world);
        await SetIncompleteWindowAsync(world, open: false);
        await fixture.ExecuteAsync(world.Database, "revoke update on public.incident from evidgate_app");

        var error = await Should.ThrowAsync<AggregateException>(() => FireSettleAsync(world));

        error.InnerExceptions.ShouldHaveSingleItem().ShouldBeOfType<PostgresException>()
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        (await IncidentTextAsync(world, incident, "context_state")).ShouldBe("pending");
    }

    [Fact]
    public async Task Settle_HeldByOneWorker_IsSkippedByAnother_WithoutWaiting()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 1);
        await using var _ = world;
        var incident = await SeedCapturedForRunsAsync(world);
        await SetIncompleteWindowAsync(world, open: false);

        await using var first = await ContractScope.BeginAsync(world.Api, world.Org);
        (await first.Resolve<SettleRunIncidentsHandler>()
            .Handle(new SettleRunIncidents(world.Project, world.Plan.RunId, 100), Ct)).ShouldBe(1);

        // The first worker has not committed: a second one that waited for its row lock would time out here.
        // Its flow is cut because a second tenant scope cannot open inside the first one's.
        Task<int> second;
        using (ExecutionContext.SuppressFlow())
        {
            second = Task.Run(() => SettleRunAsync(world), Ct);
        }

        (await second.WaitAsync(TimeSpan.FromSeconds(20), Ct)).ShouldBe(0);

        await first.CommitAsync();
        (await IncidentSettleAuditsAsync(world, incident)).ShouldBe(1);
    }

    [Fact]
    public async Task Settle_StatementCount_DoesNotGrowWithIncidents_AndLocksTheAuditChainOnce()
    {
        var one = await SettleStatementsAsync(1);
        var four = await SettleStatementsAsync(4);

        one.ShouldNotBeEmpty();
        four.Count.ShouldBe(one.Count, string.Join(" | ", four));
        four.Count(statement => statement.Contains("pg_advisory_xact_lock", StringComparison.Ordinal)).ShouldBe(1);
    }

    // The audit rows are inserted one by one by the audit trail itself, so they are left out of the count.
    private async Task<List<string>> SettleStatementsAsync(int count)
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, count);
        await using var _ = world;
        var recorded = await RecordFailedRunAsync(world, count);
        for (var i = 0; i < count; i++)
        {
            (await CaptureAsync(world, recorded.Incidents[i])).ShouldBe(1);
            await SeedReadyArtifactAsync(world, i, recorded.Attempts[i], "trace");
        }

        await SetIncompleteWindowAsync(world, open: false);
        world.Api.Statements.Clear();
        (await SettleRunAsync(world)).ShouldBe(count);
        return
        [
            .. RetrievalStatements(world.Api.Statements.Snapshot()).Where(statement =>
                !statement.Contains("insert into public.audit_log", StringComparison.OrdinalIgnoreCase)),
        ];
    }

    private async Task<Guid> SeedCapturedForRunsAsync(World world)
    {
        var recorded = await RecordFailedRunAsync(world, 1);
        (await CaptureAsync(world, recorded.Incidents[0])).ShouldBe(1);
        return recorded.Incidents[0];
    }

    private async Task<CrashScenario> SeedCrashScenarioAsync()
    {
        var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 3);
        var recorded = await RecordFailedRunAsync(world, 3);
        var order = recorded.Incidents
            .Select((id, index) => (Id: id, Attempt: recorded.Attempts[index]))
            .OrderBy(pair => pair.Id)
            .ToArray();
        var complete = order[0];
        var completeIndex = Array.IndexOf(recorded.Attempts, complete.Attempt);
        await SeedReadyArtifactAsync(world, completeIndex, complete.Attempt, "trace");
        await SeedReadyArtifactAsync(world, completeIndex, complete.Attempt, "dom_snapshot");
        await SeedReadyArtifactAsync(world, completeIndex, complete.Attempt, "a11y_snapshot");
        (await CaptureAsync(world, complete.Id)).ShouldBe(1);
        foreach (var other in order.Skip(1))
        {
            (await CaptureAsync(world, other.Id)).ShouldBe(1);
        }

        var secondIndex = Array.IndexOf(recorded.Attempts, order[1].Attempt);
        var poison = await SeedArtifactAsync(
            world, world.Org, world.Project, world.Plan.Executions[secondIndex].ExecutionKey, 1, complete.Attempt,
            "dom_snapshot", "ready");
        await SetIncompleteWindowAsync(world, open: false);
        return new(dedicated, world, complete.Id, [.. order.Skip(1).Select(pair => pair.Id)], poison);
    }

    private async Task<Guid> SeedRunWithRunIdAsync(World world, Guid runId)
    {
        await using var owner = await OwnerScopeAsync(world);
        (await owner.ExecuteAsync(
            """
            insert into public.run
              (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id,
               collection_deadline_at, late_window_minutes)
            select @id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id,
                   now() + interval '2 hours', 1440
              from public.run where org_id = @org_id and id = @own
            """,
            ("id", runId), ("org_id", world.Org), ("own", world.Plan.RunId))).ShouldBe(1);
        (await owner.ExecuteAsync(
            """
            insert into public.planned_execution
              (id, org_id, run_id, execution_key, case_revision_id, variant_hash, target_env, shard_id)
            select gen_random_uuid(), org_id, @id, execution_key, case_revision_id, variant_hash, target_env, shard_id
              from public.planned_execution where org_id = @org_id and run_id = @own
            """,
            ("id", runId), ("org_id", world.Org), ("own", world.Plan.RunId))).ShouldBe(world.Plan.Executions.Count);
        await owner.CommitAsync();
        return runId;
    }

    private async Task<World> AddSecondOrgAsync(World world, int executions = 1)
    {
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(world.Client, user, Unique.Slug("incident-other"));
        var project = await CreateProjectAsync(world.Client, user, org, "incident-probe");
        var plan = await EvaluationPlanSeeder.SeedAsync(fixture, world.Database, org, executions);
        return world with { Org = org, Project = project, Plan = plan };
    }

    private sealed class EventLogSink : ILogger<IncidentContextSettleTaskHandler>
    {
        private readonly ConcurrentQueue<(EventId Id, LogLevel Level, string Message, string? State)> _entries = new();

        internal (EventId Id, LogLevel Level, string Message, string? State)[] Entries => [.. _entries];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var pairs = state is IEnumerable<KeyValuePair<string, object?>> items
                ? string.Join("|", items.Select(pair => pair.Key + "=" + pair.Value))
                : null;
            _entries.Enqueue((eventId, logLevel, formatter(state, exception), pairs));
        }
    }
}
