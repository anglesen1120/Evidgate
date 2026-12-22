using Evidgate.Testing;
using Xunit;

namespace Hosts.IntegrationTests;

public sealed partial class OptionsValidationTests
{
    /// <summary>
    /// An intake caps section outside its ranges stops the Api at boot with the section named and no stack
    /// trace, instead of letting the first document intake run under a loosened limit.
    /// </summary>
    /// <param name="variable">The environment variable that carries the bad value.</param>
    /// <param name="value">The refused value.</param>
    /// <param name="named">The configuration key the refusal must name.</param>
    [Theory]
    [InlineData("EVIDGATE__AUTHORING__GENERATION__ROUTING__CAPS__MAXDOCUMENTBYTES", "0", "EVIDGATE:Authoring:Generation:Routing:Caps:MaxDocumentBytes")]
    [InlineData("EVIDGATE__AUTHORING__GENERATION__ROUTING__CAPS__MAXCONCURRENTEXTRACTIONSPERTENANT", "65", "EVIDGATE:Authoring:Generation:Routing:Caps:MaxConcurrentExtractionsPerTenant")]
    public async Task Invalid_Intake_Caps_Option_Fails_Startup_Cleanly(string variable, string value, string named)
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
                [variable] = value,
                [IsolationSelfCheckEnvironment.Variable] = IsolationSelfCheckEnvironment.Disabled,
            },
            statingNoHealingProvider: true);

        var output = result.Stdout + result.Stderr;
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Configuration invalid:", output, StringComparison.Ordinal);
        Assert.Contains(named, output, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("   at ", output, StringComparison.Ordinal);
    }
}
