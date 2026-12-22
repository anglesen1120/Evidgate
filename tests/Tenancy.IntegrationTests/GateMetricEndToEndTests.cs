using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Domain;
using Evidgate.Modules.Usage.Application.GateMetrics;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The snapshot job over real PostgreSQL, nothing faked but the clock: two organizations with known activity over
/// four ISO weeks across a year boundary, read back through the operator definer and compared with hand-computed
/// numbers.
/// </summary>
[Trait("Category", "Docker")]
public sealed class GateMetricEndToEndTests
{
    // Monday of ISO week 6 of 2026: the window ends here, so the week of 2026-02-02 is still open.
    private static readonly DateTimeOffset Now = new(2026, 2, 2, 0, 5, 0, TimeSpan.Zero);

    private readonly PostgresTenancyFixture _fixture;

    public GateMetricEndToEndTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    private sealed record Org(Guid Id, Guid Project);

    private sealed record World(
        TenancyApiFactory Api,
        DedicatedDatabase Database,
        Org First,
        Org Second) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Api.DisposeAsync();
            await Database.DisposeAsync();
        }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Job_TwoOrgsOverFourIsoWeeks_WritesHandComputedG1Numbers()
    {
        await using var world = await StartAsync();

        // The purpose filter is what this case proves, so the other purpose's row needs no incident behind it.
        await _fixture.ExecuteAsync(
            world.Database,
            "alter table public.healing_llm_call drop constraint healing_llm_call_incident_required_check");

        // First org: weeks of 12-22, 12-29 (both sides of the new year), 01-12 and 01-19, so four weeks and a return.
        var firstRun = await SeedCallAsync(world, world.First, 600, "2025-12-28T23:59:59Z");
        await SettleAsync(world, world.First, firstRun);
        await SeedCallAsync(world, world.First, 100, "2025-12-29T00:00:00Z");
        await SeedCallAsync(world, world.First, 999, "2025-12-29T01:00:00Z", purpose: "triage_hypothesis");
        await SeedCallAsync(world, world.First, null, "2026-01-01T02:00:00Z", status: "blocked_leak");
        await SeedGenerationAsync(world, world.First, firstRun, 5_000, "2025-12-28T23:59:59Z");
        await SeedGenerationAsync(world, world.First, null, null, "2025-12-29T00:00:00Z");
        await SeedGenerationAsync(world, world.First, null, null, "2026-01-01T10:00:00Z");
        await SeedGenerationAsync(world, world.First, null, null, "2026-01-12T09:00:00Z");
        await SeedGenerationAsync(world, world.First, null, null, "2026-01-19T09:00:00Z");
        // At the closure instant: outside the window.
        await SeedGenerationAsync(world, world.First, null, null, "2026-02-02T00:00:00Z");

        // Second org: one week only, spanning the year boundary, plus one export and one import in that week.
        var secondRun = await SeedCallAsync(world, world.Second, 300, "2025-12-31T12:00:00Z");
        await SettleAsync(world, world.Second, secondRun);
        await SeedGenerationAsync(world, world.Second, secondRun, 7_000, "2025-12-31T12:00:00Z");
        await SeedGenerationAsync(world, world.Second, null, null, "2026-01-02T12:00:00Z");
        await SeedAuditAsync(world, world.Second, "authoring.import", "2026-01-03T08:00:00Z", 1000);
        await SeedAuditAsync(world, world.Second, "authoring.export", "2026-01-03T09:00:00Z", 1001);

        await RunJobAsync(world);
        var rows = await LatestAsync(world);

        rows.Count.ShouldBe(6);
        Row(rows, "g1_active_teams").ShouldBe(new Stored(2m, null, 2m, null));
        Row(rows, "g1_teams_three_weeks").ShouldBe(new Stored(1m, 2m, 1m, null));
        Row(rows, "g1_weekly_return").ShouldBe(new Stored(1m, 2m, 0.5m, null));
        Row(rows, "g1_exports").ShouldBe(new Stored(1m, null, 1m, null));
        Row(rows, "g1_usage_share").Reason.ShouldBe("insufficient_sample");

        // 600 + 100 (a retry attempt) + 300 provider micro over two actions; the billed 12 000 never enters.
        var cost = Row(rows, "g1_cost_per_ai_action");
        cost.Reason.ShouldBeNull();
        cost.Numerator.ShouldBe(1_000m);
        cost.Denominator.ShouldBe(2m);
        cost.Value.ShouldBe(500m);
    }

    [Fact]
    public async Task TwoWorkersAtOnce_EveryCurrentValueComesFromTheLaterFire()
    {
        await using var world = await StartAsync();
        await SeedGenerationAsync(world, world.First, null, null, "2026-01-12T09:00:00Z");

        await Task.WhenAll(RunJobAsync(world), RunJobAsync(world));

        var history = await StampsAsync(world, latestOnly: false);
        var current = await StampsAsync(world, latestOnly: true);
        history.Count.ShouldBe(12);
        history.Select(row => row.ComputedAt).Distinct().Count().ShouldBe(2);
        current.Select(row => row.Metric).ShouldBeUnique();
        current.Count.ShouldBe(6);
        var later = history.Max(row => row.ComputedAt);
        current.ShouldAllBe(row => row.ComputedAt == later);
    }

    private sealed record Stamp(string Metric, DateTime ComputedAt);

    private async Task<List<Stamp>> StampsAsync(World world, bool latestOnly)
    {
        await using var connection = new NpgsqlConnection(_fixture.AppConnectionString(world.Database));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "select metric, computed_at from evidgate.read_gate_metric_snapshots('g1', null, null, null, @latest, null, null, 200)",
            connection);
        command.Parameters.AddWithValue("latest", latestOnly);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);

        var rows = new List<Stamp>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add(new Stamp(reader.GetString(0), reader.GetDateTime(1)));
        }

        return rows;
    }

    private Task<World> StartAsync() =>
        _fixture.StartDedicatedAsync(async database =>
        {
            var api = TenancyApiFactory.RealResolver(
                _fixture.AppConnectionString(database),
                services: services =>
                {
                    services.RemoveAll<IWorkerSchedDataSource>();
                    services.AddSingleton<IWorkerSchedDataSource>(new AiSpendSweepRoleSource(_fixture, database.Name));
                });
            using var client = api.CreateClient();
            var user = Guid.CreateVersion7();
            var first = await CreateOrgAsync(client, user, Unique.Slug("gate-a"));
            var firstProject = await CreateProjectAsync(client, user, first, "checkout");
            var second = await CreateOrgAsync(client, user, Unique.Slug("gate-b"));
            var secondProject = await CreateProjectAsync(client, user, second, "billing");

            return new World(api, database, new Org(first, firstProject), new Org(second, secondProject));
        });

    private static async Task<T> InTenantAsync<T>(
        World world,
        Org org,
        Func<IServiceProvider, CancellationToken, Task<T>> work)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var services = world.Api.Services.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(org.Id, org.Project, false, cancellationToken);
        var result = await work(services.ServiceProvider, cancellationToken);
        await scope.CommitAsync(cancellationToken);
        return result;
    }

    private async Task<Guid> SeedCallAsync(
        World world,
        Org org,
        long? costMicro,
        string createdAt,
        string status = "ok",
        string purpose = "authoring_generation")
    {
        var id = Guid.CreateVersion7();
        var cost = costMicro?.ToString(CultureInfo.InvariantCulture) ?? "null";
        var report = status == "blocked_leak" ? $"'sha256:{new string('c', 64)}'" : "null";
        await _fixture.ExecuteAsync(world.Database, $"""
            insert into public.healing_llm_call
                (id, org_id, project_id, purpose, model, prompt_version, status, cost_micro, created_at,
                 redaction_report_hash)
            values ('{id:D}', '{org.Id:D}', '{org.Project:D}', '{purpose}', 'test-model', 'v1', '{status}',
                    {cost}, '{createdAt}', {report})
            """);
        return id;
    }

    private static async Task SettleAsync(World world, Org org, Guid callId)
    {
        var granted = await InTenantAsync(world, org, (provider, ct) =>
            provider.GetRequiredService<AiCreditWriter>()
                .AppendAsync(
                    org.Id,
                    new CreditEntryRequest(CreditEntryKind.Grant, 1_000, null, Guid.NewGuid().ToString("N"), null),
                    ct)
                .AsTask());
        granted.IsSuccess.ShouldBeTrue(granted.Error?.Message);

        var reserved = await InTenantAsync(world, org, (provider, ct) =>
            provider.GetRequiredService<IAiCreditMeter>().ReserveAsync(org.Id, org.Project, callId, 400, ct).AsTask());
        reserved.IsSuccess.ShouldBeTrue(reserved.Error?.Message);

        var settled = await InTenantAsync(world, org, (provider, ct) =>
            provider.GetRequiredService<IAiCreditMeter>().SettleAsync(org.Id, callId, 400, 400, 400, ct).AsTask());
        settled.ShouldBeTrue();
    }

    // The generation guard accepts only a queued insert followed by the running and terminal updates.
    private Task SeedGenerationAsync(World world, Org org, Guid? runId, long? costMicro, string createdAt)
    {
        var id = Guid.CreateVersion7();
        var key = "generation-" + id.ToString("N");
        var hash = "sha256:" + new string('b', 64);
        var run = runId is { } value ? $"'{value:D}'" : "null";
        var cost = costMicro?.ToString(CultureInfo.InvariantCulture) ?? "null";

        return _fixture.ExecuteAsync(world.Database, $$"""
            insert into public.authoring_generation
                (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
                 output_kind, output_schema_version, prompt_version, model_tier, model, input_hash, cache_key,
                 idempotency_key, request_hash, requested_by, created_at)
            values ('{{id:D}}', '{{org.Id:D}}', '{{org.Project:D}}', 'checklist', '[]'::jsonb, '{}'::jsonb,
                    '{}'::jsonb, '{}'::jsonb, 'checklist', 'v1', 'v1', 'small', 'test-model', '{{hash}}', '{{hash}}',
                    '{{key}}', '{{hash}}', null, '{{createdAt}}');
            update public.authoring_generation set state = 'running', started_at = now() where id = '{{id:D}}';
            update public.authoring_generation
               set state = 'succeeded', finished_at = now(), outcome_code = 'ok',
                   ai_run_id = {{run}}, cost_micro = {{cost}}
             where id = '{{id:D}}';
            """);
    }

    // The chain guard stamps the real clock, so a past-dated row is seeded with it off.
    private Task SeedAuditAsync(World world, Org org, string action, string createdAt, int seq) =>
        _fixture.ExecuteAsync(world.Database, $"""
            alter table public.audit_log disable trigger audit_log_chain_guard;
            insert into public.audit_log
                (id, org_id, seq, actor_type, actor_id, action, prev_hash, entry_hash, created_at, project_id)
            values (gen_random_uuid(), '{org.Id:D}', {seq}, 'user', 'seed', '{action}',
                    sha256(convert_to('p{seq}', 'UTF8')), sha256(convert_to('e{seq}', 'UTF8')),
                    timestamptz '{createdAt}', '{org.Project:D}');
            alter table public.audit_log enable trigger audit_log_chain_guard;
            """);

    private static async Task RunJobAsync(World world)
    {
        await using var services = world.Api.Services.CreateAsyncScope();
        var handler = ActivatorUtilities.CreateInstance<GateMetricSnapshotTaskHandler>(
            services.ServiceProvider,
            new FixedClock());

        // A page of one org proves the keyset paging over the org definer reaches the second org.
        await handler.HandleAsync(new GateMetricSnapshotPayload(1), null, TestContext.Current.CancellationToken);
    }

    private sealed record Stored(decimal? Numerator, decimal? Denominator, decimal? Value, string? Reason);

    private async Task<Dictionary<string, Stored>> LatestAsync(World world)
    {
        await using var connection = new NpgsqlConnection(_fixture.AppConnectionString(world.Database));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            select metric, numerator, denominator, value, unavailable_reason
              from evidgate.read_gate_metric_snapshots('g1', null, null, null, true, null, null, 200)
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);

        var rows = new Dictionary<string, Stored>(StringComparer.Ordinal);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows[reader.GetString(0)] = new Stored(
                await reader.IsDBNullAsync(1, TestContext.Current.CancellationToken) ? null : reader.GetDecimal(1),
                await reader.IsDBNullAsync(2, TestContext.Current.CancellationToken) ? null : reader.GetDecimal(2),
                await reader.IsDBNullAsync(3, TestContext.Current.CancellationToken) ? null : reader.GetDecimal(3),
                await reader.IsDBNullAsync(4, TestContext.Current.CancellationToken) ? null : reader.GetString(4));
        }

        return rows;
    }

    private static Stored Row(Dictionary<string, Stored> rows, string metric) => rows[metric];
}
