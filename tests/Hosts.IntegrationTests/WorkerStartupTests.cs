using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// Worker start-failure contract (D5): a process that cannot bring up its
/// readiness surface must exit non-zero rather than report success. Real process
/// so the host's own exit code is observed.
/// </summary>
public sealed class WorkerStartupTests
{
    private const string DeadConnectionString =
        "Host=127.0.0.1;Port=1;Username=evidgate_app;Password=y;Database=evidgate;Timeout=2";

    [Fact]
    public async Task HealthPort_In_Use_Exits_NonZero()
    {
        // Hold the port the Worker will be told to bind. Bind the wildcard address
        // the Worker itself uses: a loopback-only bind would coexist with the
        // Worker's wildcard bind because .NET sets SO_REUSEADDR.
        var occupied = new TcpListener(IPAddress.Any, 0);
        occupied.Start();
        var port = ((IPEndPoint)occupied.LocalEndpoint).Port;

        try
        {
            using var process = ProcessRunner.Start(
                HostLocator.AppHost("Evidgate.Worker"),
                WorkerChildEnvironment.Build(
                    DeadConnectionString, WorkerChildEnvironment.Unreachable, port, isolationSelfCheckDisabled: true));

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            ProcessRunner.Result result;
            try
            {
                result = await ProcessRunner.WaitForExitAsync(process, timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill();
                throw new TimeoutException("the Worker did not exit after failing to bind its readiness port");
            }

            Assert.NotEqual(0, result.ExitCode);

            var output = result.Stdout + result.Stderr;
            Assert.Contains("cannot bind port", output, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(port.ToString(CultureInfo.InvariantCulture), output, StringComparison.Ordinal);
        }
        finally
        {
            occupied.Stop();
        }
    }

    /// <summary>
    /// Reading reports is on by default, so a Worker without its parse child must not come up: it exits with the
    /// parse-child code and one line naming the path it tried.
    /// </summary>
    [Fact]
    public async Task Boot_MissingParseChild_ExitsWithItsCodeAndNamesThePath()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "Evidgate.Parser.dll");
        var environment = WorkerChildEnvironment.Build(
            DeadConnectionString, WorkerChildEnvironment.Unreachable, HostLocator.FreePort(),
            isolationSelfCheckDisabled: true);
        var worker = HostLocator.AppHost("Evidgate.Worker");
        var token = TestContext.Current.CancellationToken;

        // Control: the same environment boots on the child the build put beside the Worker.
        var port = environment["EVIDGATE__WORKER__HEALTHPORT"];
        var control = await ProcessRunner.RunThenSigtermAsync(
            worker, environment, $"http://127.0.0.1:{port}/internal/health/live", TimeSpan.FromSeconds(60), token);
        Assert.Equal(0, control.ExitCode);

        environment["EVIDGATE__PARSE__CHILDPATH"] = missing;

        using var process = ProcessRunner.Start(worker, environment);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));

        try
        {
            var refusal = await ProcessRunner.WaitForExitAsync(process, timeout.Token);

            Assert.Equal(Evidgate.Worker.WorkerHost.ParseChildExitCode, refusal.ExitCode);
            Assert.Contains(
                $"Parse child check failed: the child assembly is missing (child path: {missing})",
                refusal.Stderr,
                StringComparison.Ordinal);
        }
        finally
        {
            await ProcessRunner.StopAsync(process);
        }
    }

    [Fact]
    public async Task Boot_InvariantGlobalization_RefusesToStartWithoutNfc()
    {
        // The environment variable decides before the runtimeconfig, so an explicit 0 makes the control independent
        // of whatever the test host inherited, and 1 forces the invariant mode the Worker must refuse.
        var worker = HostLocator.AppHost("Evidgate.Worker");
        var token = TestContext.Current.CancellationToken;
        var port = HostLocator.FreePort();
        var environment = WorkerChildEnvironment.Build(
            DeadConnectionString, WorkerChildEnvironment.Unreachable, port, isolationSelfCheckDisabled: true);
        environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "0";

        var control = await ProcessRunner.RunThenSigtermAsync(
            worker, environment, $"http://127.0.0.1:{port}/internal/health/live", TimeSpan.FromSeconds(30), token);
        Assert.Equal(0, control.ExitCode);

        environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1";
        using var process = ProcessRunner.Start(worker, environment);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var refusal = await ProcessRunner.WaitForExitAsync(process, timeout.Token);
            Assert.Equal(Evidgate.Worker.WorkerHost.ConfigurationExitCode, refusal.ExitCode);
            Assert.Contains("NFC", refusal.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            await ProcessRunner.StopAsync(process);
        }
    }
}
