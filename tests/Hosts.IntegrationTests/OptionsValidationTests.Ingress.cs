using Evidgate.Testing;
using Xunit;

namespace Hosts.IntegrationTests;

public sealed partial class OptionsValidationTests
{
    /// <summary>
    /// The ingress limits are server limits the limiter cannot honour when out of range; a bad value stops the Api at
    /// boot with the configuration key named and no stack trace.
    /// </summary>
    /// <param name="environment">The host environment; Production is the deployed stance.</param>
    /// <param name="variable">The environment variable that carries the bad value.</param>
    /// <param name="value">The refused value.</param>
    /// <param name="named">The configuration key the refusal must name.</param>
    [Theory]
    [InlineData("Production", "EVIDGATE__API__INGRESS__MAXREQUESTHEADERBYTES", "512", "EVIDGATE__API__INGRESS__MAXREQUESTHEADERBYTES")]
    [InlineData("Production", "EVIDGATE__API__INGRESS__MAXREQUESTHEADERCOUNT", "4", "EVIDGATE__API__INGRESS__MAXREQUESTHEADERCOUNT")]
    [InlineData("Production", "EVIDGATE__API__INGRESS__REQUESTHEADERSTIMEOUTSECONDS", "0", "EVIDGATE__API__INGRESS__REQUESTHEADERSTIMEOUTSECONDS")]
    [InlineData("Production", "EVIDGATE__API__INGRESS__MINDATAGRACESECONDS", "1", "EVIDGATE__API__INGRESS__MINDATAGRACESECONDS")]
    [InlineData("Production", "EVIDGATE__API__INGRESS__ORGREADPERMITS", "0", "EVIDGATE__API__INGRESS__ORGREADPERMITS")]
    [InlineData("Production", "EVIDGATE__API__INGRESS__MAXADDRESSPARTITIONS", "1048577", "EVIDGATE__API__INGRESS__MAXADDRESSPARTITIONS")]
    [InlineData("Development", "EVIDGATE__API__INGRESS__ANONYMOUSPERMITS", "0", "EVIDGATE__API__INGRESS__ANONYMOUSPERMITS")]
    public async Task Invalid_Ingress_Limit_Option_Fails_Startup_Cleanly(
        string environment, string variable, string value, string named)
    {
        var result = await RunUntilExitAsync(
            HostLocator.AppHost("Evidgate.Api"),
            new Dictionary<string, string>
            {
                ["ASPNETCORE_URLS"] = $"http://127.0.0.1:{HostLocator.FreePort()}",
                ["ASPNETCORE_ENVIRONMENT"] = environment,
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
