using System.Collections.Concurrent;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Application.Sweeps;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The shared consistency sweep over the real queue and schedule: a participant registers the interface and nothing
/// else, two fires and two workers run it once per organization, and one participant's failure costs no other its
/// writes while the task stays to be retried.
/// </summary>
[Trait("Category", "Docker")]
public sealed class ConsistencySweepTests
{
    private const string MaintenanceQueue = "maintenance";

    private static readonly DateTimeOffset FireAt = new(2026, 3, 1, 0, 47, 0, TimeSpan.Zero);

    private readonly PostgresTenancyFixture _fixture;

    public ConsistencySweepTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RegisteredParticipantRunsOnSharedTick()
    {
        var calls = new ConcurrentQueue<Guid>();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(
            database.Name,
            services => services.AddSingleton<IConsistencySweepParticipant>(provider =>
                new ProbeParticipant("probe", provider.GetRequiredService<ITenantDb>(), calls, fails: false)));
        var runner = world.Host.Services.GetRequiredService<TaskScheduleRunner>();
        var consumer = world.Host.Services.GetRequiredService<TaskConsumer>();

        await Task.WhenAll(runner.RunOnceAsync(FireAt, Token), runner.RunOnceAsync(FireAt, Token));
        // A second scan of the same cycle, as a retry or a second worker would run it.
        var scan = new ConsistencySweepScanTaskHandler(
            new SweepRoleSource(_fixture, world.Database),
            world.Host.Services.GetRequiredService<ITaskQueueWriter>(),
            NullLogger<ConsistencySweepScanTaskHandler>.Instance);
        var cycle = new ConsistencySweepPayload(ConsistencySweeps.Cycle(FireAt));
        await Task.WhenAll(
            scan.HandleAsync(cycle, null, Token).AsTask(),
            scan.HandleAsync(cycle, null, Token).AsTask());
        await Task.WhenAll(DrainAsync(consumer), DrainAsync(consumer));

        calls.Count(org => org == world.Org).ShouldBe(1);
        (await OrgTaskCountAsync(world, "done")).ShouldBe(1);
        (await ProbeRowsAsync(world, "probe")).ShouldBe(1);
    }

    [Fact]
    public async Task ConsistencySweep_ParticipantThrows_OthersCommitAndTaskIsRetried()
    {
        var calls = new ConcurrentQueue<Guid>();
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(
            database.Name,
            services =>
            {
                services.AddSingleton<IConsistencySweepParticipant>(provider =>
                    new ProbeParticipant("thrower", provider.GetRequiredService<ITenantDb>(), calls, fails: true));
                services.AddSingleton<IConsistencySweepParticipant>(provider =>
                    new ProbeParticipant("writer", provider.GetRequiredService<ITenantDb>(), calls, fails: false));
            });

        await world.Host.Services.GetRequiredService<TaskScheduleRunner>().RunOnceAsync(FireAt, Token);
        await DrainAsync(world.Host.Services.GetRequiredService<TaskConsumer>());

        (await ProbeRowsAsync(world, "writer")).ShouldBe(1);
        (await ProbeRowsAsync(world, "thrower")).ShouldBe(0, "a failed participant's writes roll back");
        (await OrgTaskCountAsync(world, "retry")).ShouldBe(1);
    }

    private Task<IngestTestWorld> StartAsync(string database, Action<IServiceCollection> participants) =>
        IngestTestWorld.StartAsync(
            _fixture,
            IngestTestWorld.Writer(),
            database: database,
            services: services =>
            {
                services.AddEvidgateTasks(new ConfigurationBuilder().Build());
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new FakeTimeProvider(FireAt));
                services.RemoveAll<IWorkerSchedDataSource>();
                services.AddSingleton<IWorkerSchedDataSource>(_ => new SweepRoleSource(_fixture, database));
                participants(services);
            });

    private static async Task DrainAsync(TaskConsumer consumer)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (await consumer.PollOnceAsync(MaintenanceQueue, Token) == 0)
            {
                return;
            }
        }
    }

    private static Task<long> OrgTaskCountAsync(IngestTestWorld world, string state) =>
        world.CountAsync(
            "task",
            where: $"task_type = '{ConsistencySweeps.OrgTaskType}' and org_id = '{world.Org:D}' and state = '{state}'");

    private static Task<long> ProbeRowsAsync(IngestTestWorld world, string name) =>
        world.CountAsync(
            "usage_ledger_entry",
            where: $"org_id = '{world.Org:D}' and billing_key = 'sweep-probe:{name}'");

    /// <summary>Writes one tenant row on the dispatcher's transaction, then fails when told to.</summary>
    private sealed class ProbeParticipant(string name, ITenantDb db, ConcurrentQueue<Guid> calls, bool fails)
        : IConsistencySweepParticipant
    {
        public string Name => name;

        public async Task<int> SweepAsync(Guid orgId, CancellationToken cancellationToken)
        {
            calls.Enqueue(orgId);
            await db.ExecuteAsync(
                """
                insert into public.usage_ledger_entry
                  (id, org_id, metric, quantity, unit, period, billing_key, occurred_at)
                values (@id, @org_id, 'results', 1, 'batch', to_char(now() at time zone 'UTC', 'YYYY-MM'),
                        @billing_key, now())
                """,
                new { id = Guid.CreateVersion7(), org_id = orgId, billing_key = "sweep-probe:" + name },
                cancellationToken);

            return fails ? throw new InvalidOperationException("probe failure") : 1;
        }
    }
}
