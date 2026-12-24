using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The testability read model and score boundaries: a read returns the stored snapshot rather than recomputing it,
/// a sibling project answers its own evidence, a measured zero is not no-evidence, an approved case with no script
/// is still no-evidence, and an exact twelve-and-a-half percent rounds half up.
/// </summary>
public sealed partial class AuthoringTestabilityIntegrationTests
{
    [Fact]
    public async Task Testability_Read_ReturnsTheStoredSnapshot_AfterTheCaseIsRetired()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        var approved = await SeedCaseAsync(world, item, "TST-001", 2);
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");
        (await RegisterScriptAsync(world, approved, 1, bound: 1, unbound: 1, notApplicable: 0))
            .Status.ShouldBe(HttpStatusCode.Created);

        var measured = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);
        measured.Status.ShouldBe(HttpStatusCode.OK, measured.ErrorMessage);
        measured.Body.GetProperty("score").GetInt32().ShouldBe(50);
        ShouldCounts(measured, bound: 1, notApplicable: 0, unbound: 1, cases: 1, casesWithoutElementSteps: 0);
        var measuredAt = measured.Body.GetProperty("measured_at").GetDateTimeOffset();

        // A retired case drops out of a live computation, so a read that recomputed would answer no_evidence.
        await _fixture.ExecuteAsync(
            world.Database,
            $"update public.manual_test_case set state = 'retired' where id = '{approved:D}'");

        var read = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);
        read.Status.ShouldBe(HttpStatusCode.OK, read.ErrorMessage);
        read.Body.GetProperty("score").GetInt32().ShouldBe(50, "the read returns the stored measurement, never a live formula");
        read.Body.GetProperty("measured_at").GetDateTimeOffset().ShouldBe(measuredAt);
        read.Body.TryGetProperty("unavailable_reason", out _).ShouldBeFalse();
        ShouldCounts(read, bound: 1, notApplicable: 0, unbound: 1, cases: 1, casesWithoutElementSteps: 0);
        (await SnapshotCountAsync(world)).ShouldBe(1);
    }

    [Fact]
    public async Task Testability_SiblingProject_ReadsItsOwnNoEvidence_NotTheMeasuredProject()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        var approved = await SeedCaseAsync(world, item, "TST-001", 2);
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");
        (await RegisterScriptAsync(world, approved, 1, bound: 2, unbound: 0, notApplicable: 0))
            .Status.ShouldBe(HttpStatusCode.Created);

        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("testability-sibling"));
        var siblingAnswer = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{sibling:D}/testability", world.As);
        siblingAnswer.Status.ShouldBe(HttpStatusCode.OK, siblingAnswer.ErrorMessage);
        siblingAnswer.Body.GetProperty("score").ValueKind.ShouldBe(JsonValueKind.Null);
        siblingAnswer.Body.GetProperty("unavailable_reason").GetString().ShouldBe("no_evidence");
        siblingAnswer.Body.TryGetProperty("measured_at", out _).ShouldBeFalse();
        ShouldCounts(siblingAnswer, bound: 0, notApplicable: 0, unbound: 0, cases: 0, casesWithoutElementSteps: 0);

        var own = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);
        own.Status.ShouldBe(HttpStatusCode.OK, own.ErrorMessage);
        own.Body.GetProperty("score").GetInt32().ShouldBe(100);
    }

    [Fact]
    public async Task Register_ZeroScoreWithUnboundSteps_IsZeroNotUnavailable()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        var approved = await SeedCaseAsync(world, item, "TST-001", 2);
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");
        (await RegisterScriptAsync(world, approved, 1, bound: 0, unbound: 2, notApplicable: 0))
            .Status.ShouldBe(HttpStatusCode.Created);

        var answer = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("score").ValueKind.ShouldBe(JsonValueKind.Number);
        answer.Body.GetProperty("score").GetInt32().ShouldBe(0, "a measured zero is evidence, not unavailable");
        answer.Body.TryGetProperty("unavailable_reason", out _).ShouldBeFalse();
        answer.Body.TryGetProperty("measured_at", out _).ShouldBeTrue();
        ShouldCounts(answer, bound: 0, notApplicable: 0, unbound: 2, cases: 1, casesWithoutElementSteps: 0);
    }

    [Fact]
    public async Task Testability_ApprovedCaseWithNoScript_IsStillNoEvidenceWithNoMeasurement()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        _ = await SeedCaseAsync(world, item, "TST-001", 2);

        var answer = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("score").ValueKind.ShouldBe(JsonValueKind.Null);
        answer.Body.GetProperty("unavailable_reason").GetString().ShouldBe("no_evidence");
        answer.Body.TryGetProperty("measured_at", out _).ShouldBeFalse();
        ShouldCounts(answer, bound: 0, notApplicable: 0, unbound: 0, cases: 0, casesWithoutElementSteps: 0);
        (await SnapshotCountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task Register_ExactTwelvePointFivePercent_RoundsHalfUpTo13()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        var approved = await SeedCaseAsync(world, item, "TST-001", 8);
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");
        (await RegisterScriptAsync(world, approved, 1, bound: 1, unbound: 7, notApplicable: 0))
            .Status.ShouldBe(HttpStatusCode.Created);

        var answer = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("score").GetInt32().ShouldBe(13, "100 x 1/8 = 12.5 rounds half up");
        ShouldCounts(answer, bound: 1, notApplicable: 0, unbound: 7, cases: 1, casesWithoutElementSteps: 0);
    }
}
