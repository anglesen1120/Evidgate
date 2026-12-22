using System.Text;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Usage.Application.Commands;
using Evidgate.Modules.Usage.Contracts;
using Evidgate.Modules.Usage.Domain;
using Evidgate.Modules.Usage.Infrastructure.Parsing;
using Evidgate.Modules.Usage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The <c>ai_credit</c> metric is a ledger row only: a price card and a quota raise naming it are refused like any
/// non-metric name, and the roll-up recompute skips its rows instead of failing the narrowed metric check.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiCreditUsageMetricTests
{
    private const string Version = "\"2026-11-01\"";

    private readonly PostgresTenancyFixture _fixture;

    public AiCreditUsageMetricTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void PriceCard_WithAiCreditMetric_IsRefusedAsAnUnknownMetric()
    {
        var accepted = UsagePriceCardParser.Parse(Card("\"results\""));
        accepted.Violations.ShouldBeEmpty();
        accepted.Card.ShouldNotBeNull("positive control: the same card with a priced metric parses");

        var refused = UsagePriceCardParser.Parse(Card("\"ai_credit\""));
        refused.Card.ShouldBeNull();
        refused.Violations.ShouldContain(
            violation => violation.Path == "/prices/0/metric"
                && violation.Reason == UsagePriceRefusalReasons.UnknownMetric);
    }

    [Fact]
    public void QuotaRaise_WithAiCreditMetric_IsRefusedAsNotAMetric()
    {
        var project = Guid.CreateVersion7();
        var accepted = QuotaRaiseRules.Prepare(project, "2026-01", "results", 50m, "pilot");
        accepted.IsSuccess.ShouldBeTrue(accepted.Error?.Message);

        var wire = QuotaRaiseRules.Prepare(project, "2026-01", "ai_credit", 50m, "pilot");
        wire.IsSuccess.ShouldBeFalse();
        wire.Error!.Details.ShouldNotBeNull().ShouldContain(
            detail => detail.Path == "metric" && detail.Reason == "invalid_value");

        var typed = QuotaRaiseRules.Prepare(new RaiseQuotaLimit(project, "2026-01", UsageMetric.AiCredit, 50m, "pilot"));
        typed.IsSuccess.ShouldBeFalse();
        typed.Error!.Details.ShouldNotBeNull().ShouldContain(
            detail => detail.Path == "metric" && detail.Reason == "invalid_value");
    }

    [Fact]
    public async Task RollupRecompute_WithAiCreditLedgerRows_SucceedsAndWritesNoAiCreditRollup()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var slug = Unique.Slug("credit-metric");
        await _fixture.ExecuteAsync(
            database,
            $"""
            insert into public.organization (id, name, slug) values ('{org:D}', '{slug}', '{slug}');
            insert into public.project (id, org_id, name, slug) values ('{project:D}', '{org:D}', 'pp', '{slug}');
            """);

        await using var app = NpgsqlDataSource.Create(_fixture.AppConnectionString(database));
        var scopes = new NpgsqlTenantScopeFactory(app);

        await using (var scope = await scopes.BeginAsync(org, null, false, Token))
        {
            await InsertLedgerRowAsync(scope, org, project, "ai_credit", 400m, "2026-02", "ai:reserve-key");
            await InsertLedgerRowAsync(scope, org, project, "results", 2m, "2026-02", "test:results:row", amount: 4m, currency: "USD");
            await scope.CommitAsync(Token);
        }

        await using (var scope = await scopes.BeginAsync(org, null, false, Token))
        {
            await UsageRollupStore.RecomputeAsync(scope, Token);
            await scope.CommitAsync(Token);
        }

        (await _fixture.ScalarAsync<long>(
            database,
            $"select count(*) from public.usage_ledger_entry where org_id = '{org:D}' and metric = 'ai_credit'"))
            .ShouldBe(1L, "the credit ledger row is present and the recompute still succeeded");

        (await _fixture.ColumnAsync<string>(
            database,
            $"select metric from public.usage_rollup where org_id = '{org:D}' order by metric"))
            .ShouldBe(["results"], "ai_credit has no roll-up row; the check constraint would refuse one");

        var rollup = await _fixture.ScalarAsync<string>(
            database,
            $"""
            select total_quantity::text || '|' || total_amount::text || '|' || currency || '|'
                || row_count::text || '|' || gap_flag::text
              from public.usage_rollup
             where org_id = '{org:D}' and metric = 'results'
            """);
        rollup.ShouldBe("2|4|USD|1|false");

        // A credit row is neither priced nor rolled up, so the billing reads leave it out instead of reporting a gap.
        await using var services = new ServiceCollection().AddSingleton(app).AddEvidgateTenancy().BuildServiceProvider();
        await using var request = services.CreateAsyncScope();
        var requestScopes = request.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
        await using (await requestScopes.BeginAsync(org, null, true, Token))
        {
            var reads = new UsageReadStore(request.ServiceProvider.GetRequiredService<ITenantDb>());
            (await reads.ReadReconciliationAsync(org, "2026-02", 10, Token))
                .Select(row => row.Metric)
                .ShouldBe(["results"]);
            (await reads.ReadWorksheetLinesAsync(org, "2026-02", 10, Token))
                .Select(row => row.Metric)
                .ShouldBe(["results"]);
        }
    }

    private static byte[] Card(string metric) => Encoding.UTF8.GetBytes(
        "{\"rate_card_version\":" + Version
        + ",\"prices\":[{\"metric\":" + metric
        + ",\"unit_price\":\"0.0100\",\"currency\":\"USD\",\"effective_from\":\"2026-01-01T00:00:00Z\","
        + "\"effective_to\":null,\"included_quota\":null}]}");

    private static async Task InsertLedgerRowAsync(
        ITenantScope scope,
        Guid org,
        Guid project,
        string metric,
        decimal quantity,
        string period,
        string billingKey,
        decimal? amount = null,
        string? currency = null)
    {
        var token = Token;
        await using var command = new NpgsqlCommand(
            """
            insert into public.usage_ledger_entry
                (id, org_id, project_id, metric, quantity, unit, period, billing_key, occurred_at, amount, currency)
            values (@id, @org_id, @project_id, @metric, @quantity, @unit, @period, @billing_key, @occurred_at, @amount, @currency)
            """,
            scope.Connection,
            scope.Transaction);
        command.Parameters.AddWithValue("id", Guid.CreateVersion7());
        command.Parameters.AddWithValue("org_id", org);
        command.Parameters.AddWithValue("project_id", project);
        command.Parameters.AddWithValue("metric", metric);
        command.Parameters.AddWithValue("quantity", quantity);
        command.Parameters.AddWithValue("unit", metric == "ai_credit" ? "micro_credit_reserve" : "batch");
        command.Parameters.AddWithValue("period", period);
        command.Parameters.AddWithValue("billing_key", billingKey);
        command.Parameters.AddWithValue("occurred_at", new DateTimeOffset(2026, 2, 10, 9, 0, 0, TimeSpan.Zero).UtcDateTime);
        command.Parameters.AddWithValue("amount", (object?)amount ?? DBNull.Value);
        command.Parameters.AddWithValue("currency", (object?)currency ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(token);
    }
}
