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
        invoker.RequiresTenant.ShouldBeTrue("the capture runs inside the incident's tenant transaction");
    }
}
