using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The script path names a catalogue case by its <c>annotation_id</c>, the value a test carries as
/// <c>evidgate.id</c>; the server's own <c>test_case.id</c> stays the link.
/// </summary>
public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    [Fact]
    public async Task Context_AnswersTheLinkedCasesAnnotationId_AndOmitsItWithoutALink()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        var linked = await SeedCaseAsync(world, item, "GRS-001", "approved");
        var unlinked = await SeedCaseAsync(world, item, "GRS-002", "approved");
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");
        var catalogCase = await SeedCatalogCaseAsync(world);
        await LinkAsync(world, linked, catalogCase);
        var annotationId = await AnnotationIdAsync(world, catalogCase);
        annotationId.ShouldNotBe(catalogCase);

        var withLink = await ManualCaseContextAsync(world, linked);
        var withoutLink = await ManualCaseContextAsync(world, unlinked);

        withLink.GetProperty("test_case_id").GetGuid().ShouldBe(catalogCase);
        withLink.GetProperty("annotation_id").GetGuid().ShouldBe(annotationId);
        withoutLink.TryGetProperty("test_case_id", out _).ShouldBeFalse();
        withoutLink.TryGetProperty("annotation_id", out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Approve_StoresTheLinkedCasesAnnotationIdAsEvidgateId(bool linked)
    {
        await using var world = await StartAsync();
        var approved = await SeedApprovedCaseWithEnvironmentAsync(world);
        string? expected = null;
        if (linked)
        {
            var catalogCase = await SeedCatalogCaseAsync(world);
            await LinkAsync(world, approved, catalogCase);
            expected = (await AnnotationIdAsync(world, catalogCase)).ToString("D");
        }

        var script = await RegisterBoundScriptAsync(world, approved, "identity");
        var answer = await ApproveAsync(world, script.ScriptId, script.ContentHash);

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        (await _fixture.ScalarAsync<string>(
                world.Database,
                "select coalesce(evidgate_id, '-') from public.script_revision "
                + $"where org_id = '{world.Org:D}' and script_id = '{script.ScriptId:D}'"))
            .ShouldBe(expected ?? "-");
    }

    private Task<Guid> AnnotationIdAsync(World world, Guid catalogCase) =>
        _fixture.ScalarAsync<Guid>(
            world.Database, $"select annotation_id from public.test_case where id = '{catalogCase:D}'");

    private static async Task<JsonElement> ManualCaseContextAsync(World world, Guid manualCase)
    {
        var answer = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts + "/context", world.As,
            new { manual_test_case_id = manualCase, environment_key = "staging" }, NewKey());
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        return answer.Body.GetProperty("manual_case");
    }
}
