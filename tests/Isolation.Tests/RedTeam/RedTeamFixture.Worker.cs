using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Evidgate.Testing;
using Evidgate.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Isolation.Tests.RedTeam;

public partial class RedTeamFixture
{
    /// <summary>
    /// The production Worker composition over this database and bucket, built but not started: its hosted
    /// schedules and sweeps run over every org, so a test resolves and drives only what it attacks.
    /// The caller disposes the host.
    /// </summary>
    public IHost BuildWorkerHost(Action<HostApplicationBuilder>? configure = null)
    {
        var builder = WorkerHost.CreateBuilder([]);
        var settings = Store.Configuration();
        settings["EVIDGATE:Database:ConnectionString"] = AppConnectionString;
        settings["EVIDGATE:Tasks:WorkerConnectionString"] = WorkerConnectionString;
        settings["EVIDGATE:Tasks:SweepConnectionString"] = SchedulerConnectionString;
        settings["EVIDGATE:Runs:Cancel:SoftStopDelay"] = "00:00:30";
        settings["EVIDGATE:Runs:Cancel:KillDelay"] = "00:02:00";
        settings["EVIDGATE:Worker:HealthPort"] = FreePort().ToString(CultureInfo.InvariantCulture);
        settings["EVIDGATE:Worker:ReadinessPollMilliseconds"] = "100";
        settings["EVIDGATE:Parse:ChildPath"] = ParseChildAssembly.Locate();
        builder.Configuration.AddInMemoryCollection(settings);
        configure?.Invoke(builder);
        return builder.Build();
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
