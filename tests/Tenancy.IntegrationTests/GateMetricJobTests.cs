using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Usage.Application.GateMetrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The G1 snapshot job: per-org reads in tenant scopes, counts only, one write after the last org.</summary>
public sealed class GateMetricJobTests
{
    private static readonly DateTimeOffset Now = new(2025, 1, 15, 12, 0, 0, TimeSpan.Zero);
    private readonly PostgresTenancyFixture _fixture;

    public GateMetricJobTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    private static AuthoringGateFacts Facts(
        IReadOnlyList<DateOnly>? days = null,
        IReadOnlyList<Guid>? callRunIds = null,
        long cacheHits = 0,
        long noCallRuns = 0,
        long covered = 0,
        long live = 0,
        long links = 0) =>
        new(days ?? [], callRunIds ?? [], cacheHits, noCallRuns, covered, live, links);

    private static GateMetricSnapshotTaskHandler Handler(
        ServiceProvider provider,
        IGateMetricOrgSource source,
        IGateMetricSnapshotWriter writer,
        ITenantScopeFactory scopes) =>
        new(
            source,
            writer,
            scopes,
            provider.GetRequiredService<IServiceScopeFactory>(),
            new FixedClock(Now),
            NullLogger<GateMetricSnapshotTaskHandler>.Instance);

    [Fact]
    public async Task FailureAtSecondOrgWritesNothingAndReadsTheThird()
    {
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var third = Guid.CreateVersion7();
        var facts = new RecordingFactsReader(org =>
            org == second
                ? throw new InvalidOperationException("org read failed")
                : Facts(days: [new DateOnly(2025, 1, 6)]));
        var cost = new RecordingCostReader((_, _) => new AuthoringCallCost(10, 1, 0, 0, 0, 0));
        var audit = new RecordingAuditReader(_ => new AuditActionActivity([], 0));
        var writer = new RecordingWriter();
        var source = new PagedOrgSource([first, second, third]);
        using var provider = BuildProvider(facts, cost, audit);
        var handler = Handler(provider, source, writer, new PassThroughScopeFactory());

        await Should.ThrowAsync<AggregateException>(async () =>
            await handler.HandleAsync(new GateMetricSnapshotPayload(100), null, CancellationToken.None));

        facts.Calls.ShouldBe([first, second, third]);
        writer.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task WritesAllSixG1RowsOnceAfterTheLastOrg()
    {
        var orgA = Guid.CreateVersion7();
        var orgB = Guid.CreateVersion7();
        var runA = Guid.CreateVersion7();
        var facts = new RecordingFactsReader(org => org == orgA
            ? Facts(
                days: [new DateOnly(2024, 12, 9), new DateOnly(2024, 12, 30), new DateOnly(2025, 1, 6)],
                callRunIds: [runA],
                covered: 3,
                live: 4,
                links: 1)
            : Facts(days: [new DateOnly(2024, 12, 29)], covered: 1, live: 6, links: 2));
        var cost = new RecordingCostReader((org, _) =>
            org == orgA ? new AuthoringCallCost(1000, 1, 0, 1, 0, 0) : new AuthoringCallCost(500, 0, 0, 0, 0, 0));
        var audit = new RecordingAuditReader(org => org == orgA
            ? new AuditActionActivity([], 2)
            : new AuditActionActivity([], 1));
        var writer = new RecordingWriter();
        var source = new PagedOrgSource([orgA, orgB]);
        using var provider = BuildProvider(facts, cost, audit);
        var handler = Handler(provider, source, writer, new PassThroughScopeFactory());

        await handler.HandleAsync(new GateMetricSnapshotPayload(100), null, CancellationToken.None);

        writer.Calls.Count.ShouldBe(1);
        var rows = writer.Calls[0];
        rows.Count.ShouldBe(6);
        rows.Select(row => row.Metric).ShouldBe(GateMetricVocabulary.G1Metrics);
        rows.ShouldAllBe(row => row.Gate == "g1" && row.MetricVersion == 1);
        rows.Single(row => row.Metric == "g1_active_teams").Value.ShouldBe(2m);
        rows.Single(row => row.Metric == "g1_teams_three_weeks").Numerator.ShouldBe(1m);
        rows.Single(row => row.Metric == "g1_weekly_return").Value.ShouldBe(0.5m);
        rows.Single(row => row.Metric == "g1_usage_share").Value.ShouldBe(0.4m);
        rows.Single(row => row.Metric == "g1_exports").Value.ShouldBe(3m);
        rows.Single(row => row.Metric == "g1_cost_per_ai_action").Numerator.ShouldBe(1500m);
        rows[0].PeriodStart.ShouldBe(new DateOnly(2024, 12, 9));
        rows[0].PeriodEnd.ShouldBe(new DateOnly(2025, 1, 13));
    }

    [Fact]
    public async Task CostReaderReceivesOnlyAuthoringCallRunIds()
    {
        var org = Guid.CreateVersion7();
        var authoringRun1 = Guid.CreateVersion7();
        var authoringRun2 = Guid.CreateVersion7();
        var facts = new RecordingFactsReader(_ =>
            Facts(days: [new DateOnly(2025, 1, 6)], callRunIds: [authoringRun1, authoringRun2]));
        var cost = new RecordingCostReader((_, runCallIds) =>
            new AuthoringCallCost(777, runCallIds.Count, 0, 5, 0, 0));
        var audit = new RecordingAuditReader(_ => new AuditActionActivity([], 0));
        var writer = new RecordingWriter();
        using var provider = BuildProvider(facts, cost, audit);
        var handler = Handler(provider, new PagedOrgSource([org]), writer, new PassThroughScopeFactory());

        await handler.HandleAsync(new GateMetricSnapshotPayload(100), null, CancellationToken.None);

        cost.Calls.Count.ShouldBe(1);
        cost.Calls[0].Org.ShouldBe(org);
        cost.Calls[0].RunCallIds.ShouldBe([authoringRun1, authoringRun2]);
        var rows = writer.Calls.Single();
        var costRow = rows.Single(row => row.Metric == "g1_cost_per_ai_action");
        costRow.Numerator.ShouldBe(777m);
        costRow.Denominator.ShouldBe(2m);
        costRow.Value.ShouldBe(388.5m);
    }

    [Fact]
    public async Task AuditImportDaysJoinActiveDays()
    {
        var org = Guid.CreateVersion7();
        var facts = new RecordingFactsReader(_ => Facts(days: [new DateOnly(2025, 1, 6)]));
        var cost = new RecordingCostReader((_, _) => new AuthoringCallCost(0, 0, 0, 0, 0, 0));
        var audit = new RecordingAuditReader(_ =>
            new AuditActionActivity([new DateOnly(2024, 12, 23), new DateOnly(2024, 12, 30)], 0));
        var writer = new RecordingWriter();
        using var provider = BuildProvider(facts, cost, audit);
        var handler = Handler(provider, new PagedOrgSource([org]), writer, new PassThroughScopeFactory());

        await handler.HandleAsync(new GateMetricSnapshotPayload(100), null, CancellationToken.None);

        var rows = writer.Calls.Single();
        rows.Single(row => row.Metric == "g1_active_teams").Value.ShouldBe(1m);
        rows.Single(row => row.Metric == "g1_teams_three_weeks").Numerator.ShouldBe(1m);
        rows[0].PeriodStart.ShouldBe(new DateOnly(2024, 12, 23));
    }

    [Fact]
    public async Task EmptyOrgSetStillWritesSixUnavailableRows()
    {
        var facts = new RecordingFactsReader(_ => throw new InvalidOperationException("no org should be read"));
        var cost = new RecordingCostReader((_, _) => throw new InvalidOperationException("no org should be read"));
        var audit = new RecordingAuditReader(_ => throw new InvalidOperationException("no org should be read"));
        var writer = new RecordingWriter();
        using var provider = BuildProvider(facts, cost, audit);
        var handler = Handler(provider, new PagedOrgSource([]), writer, new PassThroughScopeFactory());

        await handler.HandleAsync(new GateMetricSnapshotPayload(100), null, CancellationToken.None);

        var rows = writer.Calls.Single();
        rows.Count.ShouldBe(6);
        rows.Single(row => row.Metric == "g1_active_teams").UnavailableReason.ShouldBe("insufficient_sample");
        rows.Single(row => row.Metric == "g1_exports").UnavailableReason.ShouldBe("export_not_recorded");
        rows.Single(row => row.Metric == "g1_cost_per_ai_action").UnavailableReason.ShouldBe("insufficient_sample");
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task ConcurrentWritersNeverYieldTwoCurrentValues()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        var firstId = Guid.CreateVersion7();
        var secondId = Guid.CreateVersion7();
        var first = GateMetricTestSupport.RowJson(firstId, "g1_active_teams", value: 1m, numerator: 1m);
        var second = GateMetricTestSupport.RowJson(secondId, "g1_active_teams", value: 2m, numerator: 2m);

        await Task.WhenAll(
            GateMetricTestSupport.InsertViaDefinerAsync(_fixture, database, first),
            GateMetricTestSupport.InsertViaDefinerAsync(_fixture, database, second));

        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(database));
        var latestCount = await scope.ScalarAsync<long>(
            "select count(*) from evidgate.read_gate_metric_snapshots('g1', 'g1_active_teams', null, null, true, null, null, 200)");
        var latestValue = await scope.ScalarAsync<decimal>(
            "select value from evidgate.read_gate_metric_snapshots('g1', 'g1_active_teams', null, null, true, null, null, 200)");
        var total = await scope.ScalarAsync<long>(
            "select count(*) from evidgate.read_gate_metric_snapshots('g1', 'g1_active_teams', null, null, false, null, null, 200)");

        latestCount.ShouldBe(1);
        total.ShouldBe(2);
        latestValue.ShouldBeOneOf(1m, 2m);
    }

    private static ServiceProvider BuildProvider(
        IAuthoringGateFactsReader facts,
        IAuthoringCallCostReader cost,
        IAuditActionReader audit)
    {
        var services = new ServiceCollection();
        services.AddSingleton(facts);
        services.AddSingleton(cost);
        services.AddSingleton(audit);
        return services.BuildServiceProvider();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingFactsReader(Func<Guid, AuthoringGateFacts> read) : IAuthoringGateFactsReader
    {
        public List<Guid> Calls { get; } = [];

        public ValueTask<AuthoringGateFacts> ReadAsync(
            Guid orgId,
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken)
        {
            Calls.Add(orgId);
            return ValueTask.FromResult(read(orgId));
        }
    }

    private sealed class RecordingCostReader(
        Func<Guid, IReadOnlyList<Guid>, AuthoringCallCost> read) : IAuthoringCallCostReader
    {
        public List<(Guid Org, IReadOnlyList<Guid> RunCallIds)> Calls { get; } = [];

        public ValueTask<AuthoringCallCost> ReadAsync(
            Guid orgId,
            DateTimeOffset from,
            DateTimeOffset to,
            IReadOnlyList<Guid> runCallIds,
            CancellationToken cancellationToken)
        {
            Calls.Add((orgId, runCallIds));
            return ValueTask.FromResult(read(orgId, runCallIds));
        }
    }

    private sealed class RecordingAuditReader(Func<Guid, AuditActionActivity> read) : IAuditActionReader
    {
        public Task<AuditActionActivity> ReadAuthoringActivityAsync(
            Guid orgId,
            DateOnly from,
            DateOnly to,
            CancellationToken cancellationToken) =>
            Task.FromResult(read(orgId));
    }

    private sealed class PagedOrgSource(IReadOnlyList<Guid> orgs) : IGateMetricOrgSource
    {
        public Task<IReadOnlyList<Guid>> ListAsync(
            DateOnly from,
            DateOnly to,
            Guid? after,
            int limit,
            CancellationToken cancellationToken)
        {
            var page = orgs
                .Where(org => after is null || org.CompareTo(after.Value) > 0)
                .Take(limit)
                .ToList();
            return Task.FromResult<IReadOnlyList<Guid>>(page);
        }
    }

    private sealed class RecordingWriter : IGateMetricSnapshotWriter
    {
        public List<IReadOnlyList<GateMetricSnapshotWriteRow>> Calls { get; } = [];

        public Task<int> WriteAsync(
            IReadOnlyList<GateMetricSnapshotWriteRow> rows,
            CancellationToken cancellationToken)
        {
            Calls.Add(rows.ToList());
            return Task.FromResult(rows.Count);
        }
    }

    private sealed class PassThroughScopeFactory : ITenantScopeFactory
    {
        public ITenantScope? Current => null;

        public ITenantScope Require() => throw new InvalidOperationException("no scope");

        public Task<ITenantScope> BeginAsync(
            Guid orgId,
            Guid? projectId = null,
            bool readOnlyTransaction = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<ITenantScope>(new PassThroughScope(orgId, readOnlyTransaction));
    }

    private sealed class PassThroughScope(Guid orgId, bool readOnly) : ITenantScope
    {
        public Guid OrgId { get; } = orgId;

        public Guid? ProjectId => null;

        public bool IsReadOnly { get; } = readOnly;

        public bool IsActive => true;

        public NpgsqlConnection Connection => throw new InvalidOperationException("not used");

        public NpgsqlTransaction Transaction => throw new InvalidOperationException("not used");

        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void AfterCommit(Action action) => action();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
