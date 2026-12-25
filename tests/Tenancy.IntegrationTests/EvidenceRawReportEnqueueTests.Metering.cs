// A report's results are billed like reporter events: one ledger row, whichever of the usage message and the hourly
// repair gets there first and however often the parse task runs.
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Application.Sweeps;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class EvidenceRawReportEnqueueTests
{
    [Fact]
    public async Task RawReport_RepeatedParseAndHourlySweep_WriteOneLedgerRow()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartAsync(outOfProcess: true, database.Name);
        var runId = await SeedRunAsync(world, ProducerKind);
        var artifactId = await MintAndUploadAsync(world, runId, "raw_report", XmlType, MappableUploadBody);
        await CompleteSucceedsAsync(world, artifactId);
        (await ConsumeEnqueuedReportAsync(world, artifactId)).Events.ShouldBe(1);
        (await ConsumeEnqueuedReportAsync(world, artifactId)).Events.ShouldBe(0);
        await _fixture.ExecuteAsync(
            world.Database,
            "set session_replication_role = replica; "
            + $"update public.event_batch set created_at = now() - interval '2 hours' where org_id = '{world.Org:D}'");

        await SweepAsync(world);
        (await LedgerRowsAsync(world)).ShouldBe(1, "the sweep bills the batch whose usage message is still waiting");

        await world.Host.Services.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(token);
        (await world.Host.Services.GetRequiredService<TaskConsumer>().PollOnceAsync("default", token))
            .ShouldBeGreaterThan(0);
        await SweepAsync(world);

        (await _fixture.ScalarAsync<string>(
            world.Database, "select state from public.task where task_type = 'usage.batch_accepted'")).ShouldBe("done");
        (await LedgerRowsAsync(world)).ShouldBe(1);
        (await _fixture.ScalarAsync<decimal>(
            world.Database, $"select sum(quantity) from public.usage_ledger_entry where org_id = '{world.Org:D}'"))
            .ShouldBe(1m);
    }

    private static Task SweepAsync(World world) =>
        new ConsistencySweepOrgTaskHandler(
                world.Host.Services.GetRequiredService<IServiceScopeFactory>(),
                world.Host.Services.GetRequiredService<ITenantScopeFactory>(),
                NullLogger<ConsistencySweepOrgTaskHandler>.Instance)
            .HandleAsync(new ConsistencySweepOrgPayload("test"), world.Org, TestContext.Current.CancellationToken)
            .AsTask();

    private Task<long> LedgerRowsAsync(World world) =>
        _fixture.ScalarAsync<long>(
            world.Database, $"select count(*) from public.usage_ledger_entry where org_id = '{world.Org:D}'");
}
