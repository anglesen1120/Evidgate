using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Application.Sweeps;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Usage.Application.MissingUsage;
using Evidgate.Modules.Usage.Infrastructure.Persistence;
using Evidgate.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The missing-usage repair end to end: batches come from the real ingest route, a lost message is one the queue never
/// runs, and the sweep is the dispatcher's per-organization handler over a real PostgreSQL and the real ledger.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class MissingUsageSweepTests
{
    private const string Queue = "default";

    private readonly PostgresTenancyFixture _fixture;

    public MissingUsageSweepTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MissingUsageSweep_LostUsageMessage_BillsOnceAndLaterDeliveriesChangeNothing()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(database.Name);
        await SeedQuotaCounterAsync(world);
        var batch = await PostBatchAsync(world, events: 3);
        await AgeBatchesAsync(world);

        await SweepAsync(world);

        (await LedgerCountAsync(world, world.Org)).ShouldBe(1);
        (await world.ScalarAsync<decimal>(
            $"select quantity from public.usage_ledger_entry where billing_key = 'batch:{batch:D}:event'")).ShouldBe(3m);
        (await world.ScalarAsync<string>(
            "select actor_type || '|' || actor_id || '|' || (metadata->>'count') from public.audit_log "
            + $"where org_id = '{world.Org:D}' and action = '{MissingUsageSweepParticipant.Action}'"))
            .ShouldBe("system|system|1");

        await SweepAsync(world);
        await DispatchAndRunAsync(world);

        (await LedgerCountAsync(world, world.Org)).ShouldBe(1);
        (await AuditCountAsync(world)).ShouldBe(1);
        (await world.ScalarAsync<string>("select state from public.task where task_type = 'usage.batch_accepted'"))
            .ShouldBe("done", "the late original message is a duplicate, not a conflict");
        (await world.ScalarAsync<decimal>(
            $"select used from public.quota_counter where org_id = '{world.Org:D}'")).ShouldBe(3m);

        await RecomputeAsync(world);

        (await world.ScalarAsync<decimal>(
            $"select total_quantity from public.usage_rollup where org_id = '{world.Org:D}' "
            + $"and project_id = '{world.Project:D}' and metric = 'results'")).ShouldBe(3m);
    }

    [Fact]
    public async Task MissingUsageSweep_RacingTheConsumer_WritesOneLedgerRow()
    {
        var rendezvous = new Rendezvous();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(database.Name, services =>
        {
            var registration = services.Last(item => item.ServiceType == typeof(IRunEventScope));
            services.Remove(registration);
            services.AddScoped<IRunEventScope>(provider => new RendezvousScope(
                (IRunEventScope)ActivatorUtilities.CreateInstance(provider, registration.ImplementationType!),
                rendezvous));
        });
        await PostBatchAsync(world, events: 2);
        await AgeBatchesAsync(world);
        // Armed only now: the ingest route reads the same seam.
        rendezvous.Armed = true;

        await Task.WhenAll(SweepAsync(world), DispatchAndRunAsync(world));

        rendezvous.Arrived.ShouldBe(2, "both writers must have found the batch unbilled");
        (await LedgerCountAsync(world, world.Org)).ShouldBe(1);
        (await world.ScalarAsync<string>("select state from public.task where task_type = 'usage.batch_accepted'"))
            .ShouldBe("done");
    }

    [Fact]
    public async Task MissingUsageSweep_UnsettledEmptyOrBilledBatches_WritesNothing()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(database.Name);
        await PostBatchAsync(world, events: 1);
        await DispatchAndRunAsync(world);
        await AgeBatchesAsync(world);
        await _fixture.ExecuteAsync(
            world.Database,
            "insert into public.event_batch (id, org_id, run_id, producer_id, event_count, bytes_in, bytes_expanded, "
            + "accepted, duplicate, request_id, created_at) values "
            + $"('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.RunId:D}', 'shard-1', 1, 1, 1, 0, 1, 'empty', "
            + "now() - interval '2 hours')");
        // Lost as well, but younger than an hour: its message may still be on the way.
        await PostBatchAsync(world, events: 1, sequenceFrom: 10);

        await SweepAsync(world);

        (await world.CountAsync("event_batch", $"org_id = '{world.Org:D}'")).ShouldBe(3);
        (await LedgerCountAsync(world, world.Org)).ShouldBe(1);
        (await AuditCountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task MissingUsageSweep_IssuedMonth_ReportsTheBatchOnceAndDoesNotBill()
    {
        using var unbilled = new UnbilledCapture();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(database.Name);
        await PostBatchAsync(world, events: 2);
        await AgeBatchesAsync(world);
        await IssueStatementAsync(world);

        await SweepAsync(world);
        await SweepAsync(world);

        unbilled.Reasons.ShouldBe([EvidgateTelemetry.UnbilledPeriodClosed]);
        (await LedgerCountAsync(world, world.Org)).ShouldBe(0);
        (await AuditCountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task MissingUsageSweep_BilledBatchOfAnIssuedMonth_IsNotReportedAsUnbilled()
    {
        using var unbilled = new UnbilledCapture();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(database.Name);
        await PostBatchAsync(world, events: 1);
        await AgeBatchesAsync(world);
        await DispatchAndRunAsync(world);
        await IssueStatementAsync(world);

        await SweepAsync(world);

        unbilled.Reasons.ShouldBeEmpty("a batch with its ledger row is not examined for repair");
        (await LedgerCountAsync(world, world.Org)).ShouldBe(1);
        (await AuditCountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task MissingUsageSweep_TwoOrganizations_EachSweepBillsOnlyItsOwnBatches()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var first = await StartAsync(database.Name);
        await using var second = await StartAsync(database.Name);
        await PostBatchAsync(first, events: 1);
        await PostBatchAsync(second, events: 2);
        await AgeBatchesAsync(first);
        await AgeBatchesAsync(second);

        await SweepAsync(first);

        (await LedgerCountAsync(first, first.Org)).ShouldBe(1);
        (await LedgerCountAsync(first, second.Org)).ShouldBe(0);
        (await first.CountAsync("usage_sweep_cursor", $"org_id = '{second.Org:D}'")).ShouldBe(0);

        await SweepAsync(second);

        (await LedgerCountAsync(first, first.Org)).ShouldBe(1);
        (await second.ScalarAsync<decimal>(
            $"select quantity from public.usage_ledger_entry where org_id = '{second.Org:D}'")).ShouldBe(2m);
    }

    [Fact]
    public async Task MissingUsageSweep_ConflictingLedgerRow_ReportsItAndPassesOn()
    {
        using var unbilled = new UnbilledCapture();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(database.Name);
        await PostBatchAsync(world, events: 1);
        await AgeBatchesAsync(world);

        await using (var services = world.Host.Services.CreateAsyncScope())
        {
            var provider = services.ServiceProvider;
            await using var scope = await provider.GetRequiredService<ITenantScopeFactory>()
                .BeginAsync(world.Org, null, false, Token);
            var participant = new MissingUsageSweepParticipant(
                new ConflictingMetering(provider.GetRequiredService<IAcceptedBatchMetering>()),
                provider.GetRequiredService<MissingUsageSweepStore>(),
                provider.GetRequiredService<IAuditTrail>(),
                provider.GetRequiredService<ITenantDb>(),
                provider.GetRequiredService<ITenantScopeAccessor>(),
                TimeProvider.System,
                NullLogger<MissingUsageSweepParticipant>.Instance);

            (await participant.SweepAsync(world.Org, Token)).ShouldBe(0);
            await scope.CommitAsync(Token);
        }

        unbilled.Reasons.ShouldBe([EvidgateTelemetry.UnbilledConflict]);
        (await AuditCountAsync(world)).ShouldBe(0);
        (await world.CountAsync("usage_sweep_cursor", $"org_id = '{world.Org:D}'")).ShouldBe(1);
    }

    [Fact]
    public async Task UsageSweepCursor_BackwardMove_IsRefused()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(database.Name);
        await PostBatchAsync(world, events: 1);
        await AgeBatchesAsync(world);
        await SweepAsync(world);
        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);

        var refused = await scope.CaptureErrorAsync(
            "update public.usage_sweep_cursor set through_created_at = through_created_at - interval '1 second'");

        refused.SqlState.ShouldBe("23514");
        refused.MessageText.ShouldContain("usage_sweep_cursor_backward");
    }

    [Fact]
    public async Task MissingUsageSweep_MoreLostBatchesThanOnePassRepairs_FinishesOnTheNextPass()
    {
        const int Lost = MissingUsageSweepParticipant.MaxRepairs + 1;
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(database.Name);
        var batch = await PostBatchAsync(world, events: 1);
        await AgeBatchesAsync(world);
        await _fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                set session_replication_role = replica;
                insert into public.event_batch
                  (id, org_id, run_id, producer_id, event_count, bytes_in, bytes_expanded, accepted, duplicate,
                   request_id, created_at)
                select uuidv7(), b.org_id, b.run_id, b.producer_id, 1, 1, 1, 1, 0, 'clone-' || g,
                       b.created_at + g * interval '1 second'
                  from public.event_batch b cross join generate_series(1, {Lost - 1}) g
                 where b.id = '{batch:D}'
                """));

        await SweepAsync(world);

        (await LedgerCountAsync(world, world.Org)).ShouldBe(MissingUsageSweepParticipant.MaxRepairs);

        await SweepAsync(world);

        (await LedgerCountAsync(world, world.Org)).ShouldBe(Lost);
    }

    [Fact]
    public async Task MissingUsageSweep_LostBatchPastThePageLimit_IsBilledByTheNextPass()
    {
        const int Billed = MissingUsageSweepParticipant.PageSize * MissingUsageSweepParticipant.MaxPages;
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(database.Name);
        var lost = await PostBatchAsync(world, events: 1);
        await AgeBatchesAsync(world);
        // Billed batches that sort before the lost one, filling every page one pass may read.
        await _fixture.ExecuteAsync(
            world.Database,
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                set session_replication_role = replica;
                with clones as (
                  insert into public.event_batch
                    (id, org_id, run_id, producer_id, event_count, bytes_in, bytes_expanded, accepted, duplicate,
                     request_id, created_at)
                  select uuidv7(), b.org_id, b.run_id, b.producer_id, 1, 1, 1, 1, 0, 'billed-' || g,
                         b.created_at - g * interval '1 millisecond'
                    from public.event_batch b cross join generate_series(1, {Billed}) g
                   where b.id = '{lost:D}'
                  returning id, org_id)
                insert into public.usage_ledger_entry
                  (id, org_id, metric, quantity, unit, period, billing_key, occurred_at)
                select uuidv7(), org_id, 'results', 1, 'batch', to_char(now() at time zone 'UTC', 'YYYY-MM'),
                       'batch:' || id::text || ':event', now()
                  from clones
                """));

        await SweepAsync(world);

        (await LedgerCountAsync(world, world.Org)).ShouldBe(Billed);

        await SweepAsync(world);

        (await LedgerCountAsync(world, world.Org)).ShouldBe(Billed + 1);
    }

    private Task<IngestTestWorld> StartAsync(string database, Action<IServiceCollection>? services = null) =>
        IngestTestWorld.StartAsync(
            _fixture,
            IngestTestWorld.Writer(),
            planned: 3,
            database: database,
            services: collection =>
            {
                collection.AddEvidgateTasks(new ConfigurationBuilder().Build()).WithoutPurgeLeaseGuard();
                services?.Invoke(collection);
            });

    private static async Task<Guid> PostBatchAsync(IngestTestWorld world, int events, long sequenceFrom = 1)
    {
        var body = IngestEventBatchTests.Batch(
            [.. Enumerable.Range(0, events).Select(index => (object)IngestEventBatchTests.Event(
                Guid.CreateVersion7(),
                world.Plan.Executions[index].ExecutionKey,
                sequence: sequenceFrom + index))]);

        var answer = await IngestEventBatchTests.PostEventsAsync(world, body);

        answer.Status.ShouldBe(System.Net.HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("accepted").GetInt32().ShouldBe(events);

        return answer.Body.GetProperty("batch_id").GetGuid();
    }

    /// <summary>The dispatcher's own per-organization handler, which opens and commits each participant's scope.</summary>
    private static Task SweepAsync(IngestTestWorld world) =>
        new ConsistencySweepOrgTaskHandler(
                world.Host.Services.GetRequiredService<IServiceScopeFactory>(),
                world.Host.Services.GetRequiredService<ITenantScopeFactory>(),
                NullLogger<ConsistencySweepOrgTaskHandler>.Instance)
            .HandleAsync(new ConsistencySweepOrgPayload("test"), world.Org, Token)
            .AsTask();

    /// <summary>Moves the outbox rows to the queue and runs the metering task, the way the Worker does.</summary>
    private static async Task DispatchAndRunAsync(IngestTestWorld world)
    {
        await world.Host.Services.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(Token);
        (await world.Host.Services.GetRequiredService<TaskConsumer>().PollOnceAsync(Queue, Token))
            .ShouldBeGreaterThan(0);
    }

    /// <summary>Backdates the organization's batches past the settle age; the app role can never update them.</summary>
    private Task AgeBatchesAsync(IngestTestWorld world) =>
        _fixture.ExecuteAsync(
            world.Database,
            "set session_replication_role = replica; "
            + $"update public.event_batch set created_at = now() - interval '2 hours' where org_id = '{world.Org:D}'");

    private Task SeedQuotaCounterAsync(IngestTestWorld world) =>
        _fixture.ExecuteAsync(
            world.Database,
            "insert into public.quota_counter (id, org_id, project_id, period, metric, used, quota_limit) values "
            + $"('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', "
            + "to_char(now() at time zone 'UTC', 'YYYY-MM'), 'results', 0, 1000)");

    /// <summary>Issues a statement for the month the organization's first batch was received in.</summary>
    private Task IssueStatementAsync(IngestTestWorld world) =>
        _fixture.ExecuteAsync(
            world.Database,
            "insert into public.billing_statement (id, org_id, period, kind, total_amount, currency, line_count, "
            + "content_hash, worksheet_json, issued_by, issued_at) select "
            + $"'{Guid.CreateVersion7():D}', org_id, to_char(created_at at time zone 'UTC', 'YYYY-MM'), 'invoice', 1, "
            + $"'USD', 1, repeat('a', 64), '{{}}'::jsonb, '{Guid.CreateVersion7():D}', now() "
            + $"from public.event_batch where org_id = '{world.Org:D}' order by created_at limit 1");

    private static async Task RecomputeAsync(IngestTestWorld world)
    {
        await using var scope = await world.Host.Services.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, null, false, Token);
        await UsageRollupStore.RecomputeAsync(scope, Token);
        await scope.CommitAsync(Token);
    }

    private static Task<long> LedgerCountAsync(IngestTestWorld world, Guid org) =>
        world.CountAsync("usage_ledger_entry", $"org_id = '{org:D}'");

    private static Task<long> AuditCountAsync(IngestTestWorld world) =>
        world.CountAsync(
            "audit_log",
            string.Create(
                CultureInfo.InvariantCulture,
                $"org_id = '{world.Org:D}' and action = '{MissingUsageSweepParticipant.Action}'"));

    /// <summary>The reasons of the unbilled-batch measurements; only this class's cases ever report one.</summary>
    private sealed class UnbilledCapture : IDisposable
    {
        private readonly ConcurrentQueue<string> _reasons = new();
        private readonly MeterListener _listener = new();

        public UnbilledCapture()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Name == EvidgateTelemetry.UsageUnbilledBatchesMetricName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
                _reasons.Enqueue(tags.ToArray().Single(tag => tag.Key == "reason").Value!.ToString()!));
            _listener.Start();
        }

        public string[] Reasons => [.. _reasons];

        public void Dispose() => _listener.Dispose();
    }

    /// <summary>The real read side over a ledger that answers every write as a conflict.</summary>
    private sealed class ConflictingMetering(IAcceptedBatchMetering inner) : IAcceptedBatchMetering
    {
        public Task<IReadOnlyList<AcceptedBatch>> ListAsync(
            AcceptedBatchCursor after,
            DateTimeOffset createdBefore,
            int limit,
            CancellationToken cancellationToken) =>
            inner.ListAsync(after, createdBefore, limit, cancellationToken);

        public Task<BatchMeteringOutcome> MeterAsync(Guid batchId, CancellationToken cancellationToken) =>
            Task.FromResult(BatchMeteringOutcome.Conflict);
    }

    /// <summary>Holds both writers at the run read, after each has found no ledger row, once armed.</summary>
    private sealed class Rendezvous
    {
        private readonly TaskCompletionSource _both = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public bool Armed { get; set; }

        public int Arrived => Volatile.Read(ref _arrived);

        public Task ArriveAsync(CancellationToken token)
        {
            if (!Armed)
            {
                return Task.CompletedTask;
            }

            if (Interlocked.Increment(ref _arrived) == 2)
            {
                _both.TrySetResult();
            }

            return _both.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
        }
    }

    private sealed class RendezvousScope(IRunEventScope inner, Rendezvous rendezvous) : IRunEventScope
    {
        public async ValueTask<RunEventScope?> ReadAsync(
            Guid runId,
            IReadOnlyCollection<string> executionKeys,
            CancellationToken cancellationToken)
        {
            await rendezvous.ArriveAsync(cancellationToken);
            return await inner.ReadAsync(runId, executionKeys, cancellationToken);
        }
    }
}
