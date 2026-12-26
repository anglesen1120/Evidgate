using Evidgate.Testing;
using Xunit;

namespace Hosts.IntegrationTests;

public sealed partial class OptionsValidationTests
{
    /// <summary>
    /// A viewer origin that could reach the application, or that has no key, stops the Api at boot with the key named
    /// and no stack trace.
    /// </summary>
    /// <param name="contentOrigin">The configured viewer origin.</param>
    /// <param name="named">The configuration key the refusal must name.</param>
    [Theory]
    [InlineData("https://app.evidgate.test", "EVIDGATE:Viewer:ContentOrigin")]
    [InlineData("http://reports.viewer-content.test", "EVIDGATE:Viewer:ContentOrigin")]
    [InlineData("https://reports.viewer-content.test", "EVIDGATE:Viewer:Key")]
    public async Task Unsafe_Viewer_Origin_Fails_Startup_Cleanly(string contentOrigin, string named)
    {
        var result = await RunUntilExitAsync(
            HostLocator.AppHost("Evidgate.Api"),
            new Dictionary<string, string>
            {
                ["ASPNETCORE_URLS"] = $"http://127.0.0.1:{HostLocator.FreePort()}",
                ["ASPNETCORE_ENVIRONMENT"] = "Production",
                ["EVIDGATE__DATABASE__CONNECTIONSTRING"] = DeadConnectionString,
                ["EVIDGATE__RUNS__CANCEL__SOFTSTOPDELAY"] = "00:00:30",
                ["EVIDGATE__RUNS__CANCEL__KILLDELAY"] = "00:02:00",
                ["EVIDGATE__VIEWER__CONTENTORIGIN"] = contentOrigin,
                ["EVIDGATE__VIEWER__APPORIGIN"] = "https://app.evidgate.test",
                [IsolationSelfCheckEnvironment.Variable] = IsolationSelfCheckEnvironment.Disabled,
            },
            statingNoHealingProvider: true);

        var output = result.Stdout + result.Stderr;
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Configuration invalid:", output, StringComparison.Ordinal);
        Assert.Contains(named, output, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", output, StringComparison.Ordinal);
    }
}
