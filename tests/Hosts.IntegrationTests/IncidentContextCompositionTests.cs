using Evidgate.BuildingBlocks.Persistence.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>The Worker composes the Healing module, so a new incident's context capture has exactly one handler.</summary>
public sealed class IncidentContextCompositionTests
{
    [Fact]
    public void Worker_Composition_Wires_One_IncidentCreated_Handler()
    {
        var builder = WorkerHostFactory.Create(
            "Host=127.0.0.1;Port=1;Username=evidgate_app;Database=evidgate;Timeout=2", healthPort: 0);
        using IHost host = builder.Build();

        var invoker = host.Services.GetServices<ITaskHandlerInvoker>()
            .Where(candidate => candidate.TaskType == "incident.created")
            .ShouldHaveSingleItem();
        invoker.RequiresTenant.ShouldBeTrue("the capture's handler names a tenant");
        invoker.OpensOwnTransactions.ShouldBeTrue("the page outline is read with no transaction open");
        host.Services.GetRequiredService<Evidgate.Modules.Healing.Application.IIncidentSnapshotReader>()
            .ShouldNotBeNull();
    }

    [Fact]
    public void Worker_Composition_Wires_One_EvaluateIncidentRules_Handler()
    {
        var builder = WorkerHostFactory.Create(
            "Host=127.0.0.1;Port=1;Username=evidgate_app;Database=evidgate;Timeout=2", healthPort: 0);
        using IHost host = builder.Build();

        var invoker = host.Services.GetServices<ITaskHandlerInvoker>()
            .Where(candidate => candidate.TaskType == "evaluate_incident_rules")
            .ShouldHaveSingleItem();
        invoker.RequiresTenant.ShouldBeTrue("the rule label is written inside the incident's tenant transaction");
    }

    [Fact]
    public void Worker_Composition_Wires_One_Fingerprint_Backfill_Handler_And_Hourly_Schedule()
    {
        var builder = WorkerHostFactory.Create(
            "Host=127.0.0.1;Port=1;Username=evidgate_app;Database=evidgate;Timeout=2", healthPort: 0);
        using IHost host = builder.Build();

        var schedule = host.Services.GetServices<ScheduleDefinition>()
            .Where(definition => definition.Name == "incident-fingerprint-backfill")
            .ShouldHaveSingleItem();
        schedule.Cron.ShouldBe("0 * * * *");
        schedule.Queue.ShouldBe(EvidgateSweeps.MaintenanceQueue);
        host.Services.GetServices<ITaskHandlerInvoker>()
            .Where(candidate => candidate.TaskType == schedule.TaskType)
            .ShouldHaveSingleItem()
            .RequiresTenant.ShouldBeFalse("the due organisations are read across tenants");
    }

    [Fact]
    public void Worker_Composition_Wires_One_Incident_Context_Settle_Handler_And_Five_Minute_Schedule()
    {
        var builder = WorkerHostFactory.Create(
            "Host=127.0.0.1;Port=1;Username=evidgate_app;Database=evidgate;Timeout=2", healthPort: 0);
        using IHost host = builder.Build();

        var schedule = host.Services.GetServices<ScheduleDefinition>()
            .Where(definition => definition.Name == "incident-context-settle")
            .ShouldHaveSingleItem();
        schedule.Cron.ShouldBe("*/5 * * * *");
        schedule.Queue.ShouldBe(EvidgateSweeps.MaintenanceQueue);
        host.Services.GetServices<ITaskHandlerInvoker>()
            .Where(candidate => candidate.TaskType == schedule.TaskType)
            .ShouldHaveSingleItem()
            .RequiresTenant.ShouldBeFalse("the due organisations are read across tenants");
    }
}
