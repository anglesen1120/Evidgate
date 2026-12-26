using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>What a release summary says is missing: gaps of the release as a whole, and of components it does not list.</summary>
public sealed partial class AuthoringResultTextTests
{
    [Fact]
    public async Task ReleaseSummary_ManualEvidenceMissing_IsNamedForTheReleaseAsAWhole()
    {
        await using var world = await SeedResultWorldAsync();
        await ReleaseReportSeed.SeedDecisionAsync(
            world.Run, world.Release, world.Policy, "INCONCLUSIVE",
            ["manual_case_not_executed", "manual_evidence_missing"], [], DateTimeOffset.UtcNow, manual: true);

        var result = await SummaryResultAsync(world);

        result.GetProperty("decision").GetString().ShouldBe("INCONCLUSIVE");
        result.GetProperty("completeness").GetString().ShouldBe("incomplete");
        var gap = result.GetProperty("missing_evidence").EnumerateArray().ShouldHaveSingleItem();
        gap.GetProperty("component").ValueKind.ShouldBe(JsonValueKind.Null);
        gap.GetProperty("codes").EnumerateArray().Select(code => code.GetString())
            .ShouldBe(["manual_case_not_executed", "manual_evidence_missing"]);
    }

    [Fact]
    public async Task ReleaseSummary_MoreComponentsThanListed_NamesEveryGap()
    {
        await using var world = await SeedResultWorldAsync();
        var names = Enumerable.Range(0, 45).Select(index => $"part-{(char)('a' + (index / 26))}{(char)('a' + (index % 26))}")
            .ToList();
        await ReleaseReportSeed.SeedDecisionAsync(
            world.Run, world.Release, world.Policy, "INCONCLUSIVE", ["component_not_evaluated"],
            [.. names.Select(StoredComponent.Missing)], DateTimeOffset.UtcNow);

        var result = await SummaryResultAsync(world);

        Components(result).ShouldBe(names.Take(40));
        var gaps = result.GetProperty("missing_evidence").EnumerateArray().ToList();
        gaps.Select(row => row.GetProperty("component").GetString()).ShouldBe(names);
        foreach (var row in gaps)
        {
            row.GetProperty("codes").EnumerateArray().Select(code => code.GetString()).ShouldBe(["component_missing"]);
        }

        world.Sent.ShouldContain("component: " + names[39], Case.Sensitive);
        world.Sent.ShouldNotContain("component: " + names[40], Case.Sensitive);
    }

    // The summary of the newest decision, from the real route and Worker, with its stored facts checked.
    private static async Task<JsonElement> SummaryResultAsync(ResultWorld world)
    {
        var created = await PostAsync(world, SummaryBody(world.Release));
        created.Status.ShouldBe(HttpStatusCode.Accepted, created.Body.GetRawText());
        var id = created.Id("generation_id");
        await RunJobAsync(world, id);

        var detail = await GetAsync(world, id);
        detail.Text("state").ShouldBe("succeeded", detail.Body.GetRawText());
        await AssertStoredFactsMatchTheSchemaAsync(world, id);
        return detail.Body.GetProperty("result_text").Clone();
    }
}
