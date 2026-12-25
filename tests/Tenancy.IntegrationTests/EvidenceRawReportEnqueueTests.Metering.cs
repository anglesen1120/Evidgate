// A report's results are billed like reporter events: one ledger row, whichever of the usage message and the hourly
// repair gets there first and however often the parse task runs.
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Ingestion.Application;
using Evidgate.Modules.Ingestion.Contracts;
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

        await DeliverUsageMessageAsync(world);
        await SweepAsync(world);

        (await LedgerRowsAsync(world)).ShouldBe(1, "the late message finds the batch already billed");
        (await _fixture.ScalarAsync<decimal>(
            world.Database, $"select sum(quantity) from public.usage_ledger_entry where org_id = '{world.Org:D}'"))
            .ShouldBe(1m);
    }

    // The message the parse wrote, handed to the real metering handler the way the queue would deliver it.
    private async Task DeliverUsageMessageAsync(World world)
    {
        var token = TestContext.Current.CancellationToken;
        var services = world.Host.Services;
        var payload = await _fixture.ScalarAsync<string>(
            world.Database,
            $"select payload::text from public.outbox where org_id = '{world.Org:D}' "
            + $"and task_type = '{UsageBatchAcceptedContract.TaskType}'");
        var invoker = new TaskHandlerAdapter<MeterEventBatchPayload>(
            ActivatorUtilities.CreateInstance<MeterEventBatchTaskHandler>(services));

        await using var scope = await services.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, world.Project, cancellationToken: token);
        await invoker.InvokeAsync(payload, scope, token);
        await scope.CommitAsync(token);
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
