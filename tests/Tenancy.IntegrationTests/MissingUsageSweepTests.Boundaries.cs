using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Usage.Application.MissingUsage;
using Evidgate.Modules.Usage.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The time boundaries of the repair: the settle cutoff is strict and the month floor is included.</summary>
public sealed partial class MissingUsageSweepTests
{
    [Fact]
    public async Task MissingUsageSweep_BatchAtSettleCutoff_IsLeftForTheNextSweep()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(database.Name);
        var now = WholeSecondsNow();
        var atCutoff = await PostBatchAsync(world, events: 1);
        var older = await PostBatchAsync(world, events: 2, sequenceFrom: 10);
        await SetCreatedAtAsync(world, atCutoff, now.AddHours(-1));
        await SetCreatedAtAsync(world, older, now.AddHours(-1).AddSeconds(-1));

        (await SweepAtAsync(world, now)).ShouldBe(1);

        (await LedgerCountAsync(world, world.Org)).ShouldBe(1);
        (await LedgerCountByKeyAsync(world, atCutoff)).ShouldBe(0);
        (await LedgerCountByKeyAsync(world, older)).ShouldBe(1);

        (await SweepAtAsync(world, now.AddSeconds(1))).ShouldBe(1);

        (await LedgerCountAsync(world, world.Org)).ShouldBe(2);
        (await LedgerCountByKeyAsync(world, atCutoff)).ShouldBe(1);
    }

    [Fact]
    public async Task MissingUsageSweep_BatchAtPreviousMonthFloor_IsBilled_AndOneSecondBeforeIsNot()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(database.Name);
        var now = WholeSecondsNow();
        var floor = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(-1);
        var atFloor = await PostBatchAsync(world, events: 2);
        var beforeFloor = await PostBatchAsync(world, events: 1, sequenceFrom: 10);
        await SetCreatedAtAsync(world, atFloor, floor);
        await SetCreatedAtAsync(world, beforeFloor, floor.AddSeconds(-1));

        (await SweepAtAsync(world, now)).ShouldBe(1);

        (await LedgerCountAsync(world, world.Org)).ShouldBe(1);
        (await LedgerCountByKeyAsync(world, atFloor)).ShouldBe(1);
        (await LedgerCountByKeyAsync(world, beforeFloor)).ShouldBe(0);
        (await world.ScalarAsync<string>(
            $"select period || '|' || quantity::text from public.usage_ledger_entry where org_id = '{world.Org:D}'"))
            .ShouldBe(floor.ToString("yyyy-MM", CultureInfo.InvariantCulture) + "|2");
        (await world.ScalarAsync<Guid>(
            $"select through_batch_id from public.usage_sweep_cursor where org_id = '{world.Org:D}'"))
            .ShouldBe(atFloor);
    }

    [Fact]
    public async Task MissingUsageSweep_OrganizationWithoutAcceptedBatches_WritesNothing()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var withEmptyBatch = await StartAsync(database.Name);
        await using var withoutBatches = await StartAsync(database.Name);
        var now = WholeSecondsNow();
        await InsertEmptyBatchAsync(withEmptyBatch, now.AddHours(-2));

        (await SweepAtAsync(withEmptyBatch, now)).ShouldBe(0);
        (await SweepAtAsync(withoutBatches, now)).ShouldBe(0);

        foreach (var world in new[] { withEmptyBatch, withoutBatches })
        {
            (await world.CountAsync("usage_ledger_entry", $"org_id = '{world.Org:D}'")).ShouldBe(0);
            (await AuditCountAsync(world)).ShouldBe(0);
            (await world.CountAsync("usage_sweep_cursor", $"org_id = '{world.Org:D}'")).ShouldBe(0);
        }
    }

    [Fact]
    public async Task MissingUsageSweep_SecondOrganizationCursor_DoesNotSkipItsOwnOlderBatch()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var first = await StartAsync(database.Name);
        await using var second = await StartAsync(database.Name);
        var now = WholeSecondsNow();
        var newer = await PostBatchAsync(first, events: 1);
        var older = await PostBatchAsync(second, events: 2);
        await SetCreatedAtAsync(first, newer, now.AddHours(-2));
        await SetCreatedAtAsync(second, older, now.AddHours(-5));

        (await SweepAtAsync(first, now)).ShouldBe(1);
        (await SweepAtAsync(second, now)).ShouldBe(1);

        (await LedgerCountByKeyAsync(first, newer)).ShouldBe(1);
        (await LedgerCountByKeyAsync(second, older)).ShouldBe(1);
        (await second.ScalarAsync<decimal>(
            $"select quantity from public.usage_ledger_entry where org_id = '{second.Org:D}'")).ShouldBe(2m);
        (await first.ScalarAsync<Guid>(
            $"select through_batch_id from public.usage_sweep_cursor where org_id = '{first.Org:D}'")).ShouldBe(newer);
        (await first.ScalarAsync<Guid>(
            $"select through_batch_id from public.usage_sweep_cursor where org_id = '{second.Org:D}'")).ShouldBe(older);
    }

    private static DateTimeOffset WholeSecondsNow()
    {
        var now = DateTimeOffset.UtcNow;
        return new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, TimeSpan.Zero);
    }

    private static async Task<int> SweepAtAsync(IngestTestWorld world, DateTimeOffset now)
    {
        await using var services = world.Host.Services.CreateAsyncScope();
        var provider = services.ServiceProvider;
        await using var scope = await provider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, null, false, Token);
        var participant = new MissingUsageSweepParticipant(
            provider.GetRequiredService<IAcceptedBatchMetering>(),
            provider.GetRequiredService<MissingUsageSweepStore>(),
            provider.GetRequiredService<IAuditTrail>(),
            provider.GetRequiredService<ITenantDb>(),
            provider.GetRequiredService<ITenantScopeAccessor>(),
            new FakeTimeProvider(now),
            NullLogger<MissingUsageSweepParticipant>.Instance);

        var repaired = await participant.SweepAsync(world.Org, Token);
        await scope.CommitAsync(Token);

        return repaired;
    }

    private Task SetCreatedAtAsync(IngestTestWorld world, Guid batchId, DateTimeOffset at) =>
        _fixture.ExecuteAsync(
            world.Database,
            "set session_replication_role = replica; "
            + $"update public.event_batch set created_at = '{at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)}' "
            + $"where id = '{batchId:D}'");

    private Task InsertEmptyBatchAsync(IngestTestWorld world, DateTimeOffset at) =>
        _fixture.ExecuteAsync(
            world.Database,
            "insert into public.event_batch (id, org_id, run_id, producer_id, event_count, bytes_in, bytes_expanded, "
            + "accepted, duplicate, request_id, created_at) values "
            + $"('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.RunId:D}', 'shard-1', 1, 1, 1, 0, 1, 'empty', "
            + $"'{at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)}')");

    private static Task<long> LedgerCountByKeyAsync(IngestTestWorld world, Guid batchId) =>
        world.CountAsync(
            "usage_ledger_entry",
            $"org_id = '{world.Org:D}' and billing_key = '{UsageBatchAcceptedContract.BillingKey(batchId)}'");
}
