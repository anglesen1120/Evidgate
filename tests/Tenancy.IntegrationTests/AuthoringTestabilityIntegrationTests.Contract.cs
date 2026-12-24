using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringTestabilityIntegrationTests
{
    [Fact]
    public async Task Testability_NeverMeasuredProject_ReturnsNullWithNoEvidenceAndNoMeasuredAt()
    {
        await using var world = await StartAsync();

        var answer = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("score").ValueKind.ShouldBe(JsonValueKind.Null, "score is always serialised");
        answer.Body.GetProperty("formula_version").GetInt32().ShouldBe(1);
        answer.Body.GetProperty("unavailable_reason").GetString().ShouldBe("no_evidence");
        answer.Body.TryGetProperty("measured_at", out _).ShouldBeFalse("a never-measured project has no measurement instant");
        ShouldCounts(answer, bound: 0, notApplicable: 0, unbound: 0, cases: 0, casesWithoutElementSteps: 0);
    }

    [Fact]
    public async Task Testability_ContractShape_SerialisesExactlyTheDeclaredMembers()
    {
        await using var world = await StartAsync();

        var neverMeasured = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);
        neverMeasured.Status.ShouldBe(HttpStatusCode.OK, neverMeasured.ErrorMessage);
        PropertyNames(neverMeasured.Body).ShouldBe(["evidence_counts", "formula_version", "score", "unavailable_reason"]);
        PropertyNames(neverMeasured.Body.GetProperty("evidence_counts"))
            .ShouldBe(["bound", "cases", "cases_without_element_steps", "not_applicable", "unbound"]);

        var item = await SeedChecklistItemAsync(world);
        var approved = await SeedCaseAsync(world, item, "TST-001", 2);
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");
        (await RegisterScriptAsync(world, approved, 1, bound: 2, unbound: 0, notApplicable: 0))
            .Status.ShouldBe(HttpStatusCode.Created);

        var measured = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);
        measured.Status.ShouldBe(HttpStatusCode.OK, measured.ErrorMessage);
        PropertyNames(measured.Body).ShouldBe(["evidence_counts", "formula_version", "measured_at", "score"]);
        measured.Body.GetProperty("score").ValueKind.ShouldBe(JsonValueKind.Number);
        measured.Body.GetProperty("measured_at").ValueKind.ShouldBe(JsonValueKind.String);
        measured.Body.TryGetProperty("unavailable_reason", out _).ShouldBeFalse("a scored answer omits the optional reason");
    }

    [Fact]
    public async Task Register_Replay_AddsNoSnapshot()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        var approved = await SeedCaseAsync(world, item, "TST-001", 2);
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");

        var first = await RegisterScriptAsync(world, approved, 1, bound: 1, unbound: 1, notApplicable: 0, tag: "same");
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        (await SnapshotCountAsync(world)).ShouldBe(1);
        var measuredAt = await _fixture.ScalarAsync<DateTime>(
            world.Database,
            $"select measured_at from public.project_testability_snapshot where project_id = '{world.Project:D}'");

        var replay = await RegisterScriptAsync(world, approved, 1, bound: 1, unbound: 1, notApplicable: 0, tag: "same");
        replay.Status.ShouldBe(HttpStatusCode.OK, replay.ErrorMessage);
        replay.Id("script_id").ShouldBe(first.Id("script_id"));

        (await SnapshotCountAsync(world)).ShouldBe(1, "a replay inserted no script row, so no measurement ran");
        (await _fixture.ScalarAsync<DateTime>(
            world.Database,
            $"select measured_at from public.project_testability_snapshot where project_id = '{world.Project:D}'"))
            .ShouldBe(measuredAt);
        (await CountAsync(world, "generated_script", $"project_id = '{world.Project:D}'")).ShouldBe(1);
    }

    private static string[] PropertyNames(JsonElement element) =>
        [.. element.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)];
}
