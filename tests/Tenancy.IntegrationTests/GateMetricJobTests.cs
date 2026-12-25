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

/// <summary>The snapshot job: per-org reads in tenant scopes, counts only, one write per gate after its last org.</summary>
public sealed class GateMetricJobTests
{
    private static readonly DateTimeOffset Now = new(2025, 1, 15, 12, 0, 0, TimeSpan.Zero);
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
        var cost = new RecordingCostReader((_, _) => new AuthoringCallCost(10, 1, 0, 0, 0, 0, 0));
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
            org == orgA ? new AuthoringCallCost(1000, 1, 0, 1, 1, 0, 0) : new AuthoringCallCost(500, 0, 0, 0, 0, 0, 0));
        var audit = new RecordingAuditReader(org => org == orgA
            ? new AuditActionActivity([], 2)
            : new AuditActionActivity([], 1));
        var writer = new RecordingWriter();
        var source = new PagedOrgSource([orgA, orgB]);
        using var provider = BuildProvider(facts, cost, audit);
        var handler = Handler(provider, source, writer, new PassThroughScopeFactory());

        await handler.HandleAsync(new GateMetricSnapshotPayload(100), null, CancellationToken.None);

        writer.Calls.Count.ShouldBe(2);
        writer.Calls[1].ShouldHaveSingleItem().Gate.ShouldBe("g2");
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
            new AuthoringCallCost(777, runCallIds.Count, 0, 5, runCallIds.Count, 0, 0));
        var audit = new RecordingAuditReader(_ => new AuditActionActivity([], 0));
        var writer = new RecordingWriter();
        using var provider = BuildProvider(facts, cost, audit);
        var handler = Handler(provider, new PagedOrgSource([org]), writer, new PassThroughScopeFactory());

        await handler.HandleAsync(new GateMetricSnapshotPayload(100), null, CancellationToken.None);

        cost.Calls.Count.ShouldBe(1);
        cost.Calls[0].Org.ShouldBe(org);
        cost.Calls[0].RunCallIds.ShouldBe([authoringRun1, authoringRun2]);
        var rows = writer.Calls[0];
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
        var cost = new RecordingCostReader((_, _) => new AuthoringCallCost(0, 0, 0, 0, 0, 0, 0));
        var audit = new RecordingAuditReader(_ =>
            new AuditActionActivity([new DateOnly(2024, 12, 23), new DateOnly(2024, 12, 30)], 0));
        var writer = new RecordingWriter();
        using var provider = BuildProvider(facts, cost, audit);
        var handler = Handler(provider, new PagedOrgSource([org]), writer, new PassThroughScopeFactory());

        await handler.HandleAsync(new GateMetricSnapshotPayload(100), null, CancellationToken.None);

        var rows = writer.Calls[0];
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

        writer.Calls[1].ShouldHaveSingleItem().UnavailableReason.ShouldBe("no_shipped_scripts");
        var rows = writer.Calls[0];
        rows.Count.ShouldBe(6);
        rows.Single(row => row.Metric == "g1_active_teams").UnavailableReason.ShouldBe("insufficient_sample");
        rows.Single(row => row.Metric == "g1_exports").UnavailableReason.ShouldBe("export_not_recorded");
        rows.Single(row => row.Metric == "g1_cost_per_ai_action").UnavailableReason.ShouldBe("insufficient_sample");
    }

    [Fact]
    public async Task HandleAsync_ScriptOrgsAreListedApart_AndSummedIntoOneG2Row()
    {
        // In id order, as the source pages them: two version 7 ids of one millisecond are not ordered by creation.
        Guid[] ids = [Guid.CreateVersion7(), Guid.CreateVersion7()];
        Array.Sort(ids);
        var (first, second) = (ids[0], ids[1]);
        var stability = new FakeStabilityReader(org =>
            org == first ? new AuthoringScriptStabilityFacts(8, 6) : new AuthoringScriptStabilityFacts(4, 3));
        var writer = new RecordingWriter();
        using var provider = BuildProvider(UnreadFacts(), UnreadCost(), UnreadAudit(), stability);
        var handler = Handler(provider, new PagedOrgSource([], [first, second]), writer, new PassThroughScopeFactory());

        await handler.HandleAsync(new GateMetricSnapshotPayload(1), null, CancellationToken.None);

        stability.Calls.ShouldBe([first, second]);
        var row = writer.Calls[1].ShouldHaveSingleItem();
        row.Numerator.ShouldBe(9m);
        row.Denominator.ShouldBe(12m);
        row.Value.ShouldBe(75m);
    }

    [Fact]
    public async Task HandleAsync_G2ReadFailsForOneOrg_KeepsTheG1RowsAndWritesNoG2Row()
    {
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var stability = new FakeStabilityReader(org => org == first
            ? throw new InvalidOperationException("script read failed")
            : new AuthoringScriptStabilityFacts(20, 20));
        var writer = new RecordingWriter();
        using var provider = BuildProvider(UnreadFacts(), UnreadCost(), UnreadAudit(), stability);
        var handler = Handler(provider, new PagedOrgSource([], [first, second]), writer, new PassThroughScopeFactory());

        await Should.ThrowAsync<AggregateException>(async () =>
            await handler.HandleAsync(new GateMetricSnapshotPayload(100), null, CancellationToken.None));

        stability.Calls.ShouldBe([first, second]);
        writer.Calls.ShouldHaveSingleItem().Select(row => row.Metric).ShouldBe(GateMetricVocabulary.G1Metrics);
    }

    private static RecordingFactsReader UnreadFacts() =>
        new(_ => throw new InvalidOperationException("no activity org"));

    private static RecordingCostReader UnreadCost() =>
        new((_, _) => throw new InvalidOperationException("no activity org"));

    private static RecordingAuditReader UnreadAudit() =>
        new(_ => throw new InvalidOperationException("no activity org"));

    private static ServiceProvider BuildProvider(
        IAuthoringGateFactsReader facts,
        IAuthoringCallCostReader cost,
        IAuditActionReader audit,
        IAuthoringScriptStabilityReader? stability = null)
    {
        var services = new ServiceCollection();
        if (stability is not null)
        {
            services.AddSingleton(stability);
        }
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

    private sealed class FakeStabilityReader(
        Func<Guid, AuthoringScriptStabilityFacts> read) : IAuthoringScriptStabilityReader
    {
        public List<Guid> Calls { get; } = [];

        public ValueTask<AuthoringScriptStabilityFacts> ReadAsync(
            Guid orgId,
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken)
        {
            Calls.Add(orgId);
            return ValueTask.FromResult(read(orgId));
        }
    }

    private sealed class PagedOrgSource(
        IReadOnlyList<Guid> orgs, IReadOnlyList<Guid>? scriptOrgs = null) : IGateMetricOrgSource
    {
        public Task<IReadOnlyList<Guid>> ListAsync(
            DateOnly from,
            DateOnly to,
            Guid? after,
            int limit,
            CancellationToken cancellationToken) =>
            Page(orgs, after, limit);

        public Task<IReadOnlyList<Guid>> ListScriptOrgsAsync(
            DateOnly from,
            DateOnly to,
            Guid? after,
            int limit,
            CancellationToken cancellationToken) =>
            Page(scriptOrgs ?? [], after, limit);

        private static Task<IReadOnlyList<Guid>> Page(IReadOnlyList<Guid> source, Guid? after, int limit) =>
            Task.FromResult<IReadOnlyList<Guid>>(
                [.. source.Where(org => after is null || org.CompareTo(after.Value) > 0).Take(limit)]);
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
