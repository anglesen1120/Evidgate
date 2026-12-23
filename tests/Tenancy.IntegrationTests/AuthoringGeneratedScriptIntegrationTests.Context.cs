using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    private static readonly string[] StepPropertyNames = ["action", "expected", "no"];

    [Fact]
    public async Task Context_ReturnsOnlyNoActionExpected_NoStore_AndOneAuditWithoutStepText()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        const string secretData = "step-data-should-not-leak";
        var stepsJson = "{\"steps\":[{\"no\":1,\"action\":\"" + ActionText
            + "\",\"expected\":\"Shown\",\"data\":{\"fixture\":\"" + secretData
            + "\"}},{\"no\":2,\"action\":\"Click pay\",\"expected\":\"Paid\"}]}";
        var approved = await SeedCaseAsync(world, item, "GRS-001", "approved", stepsJson);
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");

        var answer = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts + "/context", world.As,
            new { manual_test_case_id = approved, environment_key = "staging" }, NewKey());

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("org_id").GetGuid().ShouldBe(world.Org);
        answer.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        var steps = answer.Body.GetProperty("manual_case").GetProperty("steps").EnumerateArray().ToArray();
        steps.Length.ShouldBe(2);
        foreach (var step in steps)
        {
            step.EnumerateObject()
                .Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ShouldBe(StepPropertyNames);
        }

        answer.Body.GetRawText().ShouldNotContain(secretData);

        (await AuditCountAsync(world, "authoring.script.context_read", approved)).ShouldBe(1);
        var metadata = await AuditMetadataAsync(world, "authoring.script.context_read", approved);
        metadata.ShouldNotContain(ActionText);
        metadata.ShouldNotContain("Shown");
        metadata.ShouldNotContain(secretData);

        var refused = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts + "/context", world.As,
            new { manual_test_case_id = approved, environment_key = "missing" }, NewKey());
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await AuditCountAsync(world, "authoring.script.context_read", approved)).ShouldBe(1);
    }
}
