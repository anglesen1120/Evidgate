using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using World = Tenancy.IntegrationTests.AuthoringGeneratedScriptIntegrationTests.World;

namespace Tenancy.IntegrationTests;

/// <summary>What the generation context tells the CLI to capture.</summary>
public sealed partial class GeneratedScriptFileRouteTests
{
    [Fact]
    public async Task Context_Capture_FollowsTheProjectsPolicyRows()
    {
        await using var world = await StartAsync();
        var manualCase = await Harness.SeedApprovedCaseWithEnvironmentAsync(world);

        await AssertCaptureAsync(world, manualCase, outline: true, screenshot: false);
        await SetPolicyAsync(world, Screenshot, enabled: true);
        await AssertCaptureAsync(world, manualCase, outline: true, screenshot: true);
        await SetPolicyAsync(world, Screenshot, enabled: false);
        await AssertCaptureAsync(world, manualCase, outline: true, screenshot: false);
        await SetPolicyAsync(world, Outline, enabled: false);
        await AssertCaptureAsync(world, manualCase, outline: false, screenshot: false);
    }

    private static async Task AssertCaptureAsync(World world, Guid manualCase, bool outline, bool screenshot)
    {
        var answer = await world.Client.SendAsync(
            HttpMethod.Post,
            world.Scripts + "/context",
            world.As,
            new { manual_test_case_id = manualCase, environment_key = "staging" },
            NewKey());

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var capture = answer.Body.GetProperty("capture");
        capture.GetProperty("a11y_snapshot").GetBoolean().ShouldBe(outline);
        capture.GetProperty("screenshot").GetBoolean().ShouldBe(screenshot);
        capture.GetProperty("max_files").GetInt32().ShouldBe(20);
        capture.GetProperty("max_screenshots").GetInt32().ShouldBe(10);
    }
}
