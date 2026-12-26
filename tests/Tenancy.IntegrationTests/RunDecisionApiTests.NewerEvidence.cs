using System.Text.Json;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary><c>newer_evidence_revision</c>: the answer says when a frozen revision is above the one it judged.</summary>
public sealed partial class RunDecisionApiTests
{
    [Fact]
    public async Task NewerEvidenceRevision_IsTheNewestFrozenOne_UntilItIsEvaluated()
    {
        await using var world = await StartAsync();
        var run = await SeedRunAsync(world);
        var other = await SeedRunAsync(world);
        var policy = await SeedPolicyRevisionAsync(world);
        await FreezeAsync(world, run, 1);
        await InsertEvaluationAsync(world, run, policy, new Verdict(1, "live", "PASS"));
        for (var revision = 1; revision <= 4; revision++)
        {
            await FreezeAsync(world, other, revision);
        }

        var current = await GetAsync(world, run);
        await FreezeAsync(world, run, 2);
        var second = await GetAsync(world, run);
        await FreezeAsync(world, run, 3);
        await InsertEvaluationAsync(world, run, policy, new Verdict(3, "shadow", "PASS"));
        await InsertEvaluationAsync(world, run, policy, new Verdict(2, "live", "PASS"));
        var third = await GetAsync(world, run);
        await InsertEvaluationAsync(
            world, run, policy, new Verdict(3, "live", "FAIL", Outcome: "has_failures"));
        var caughtUp = await GetAsync(world, run);

        AssertServes(current, revision: 1, "PASS");
        current.Body.GetProperty("newer_evidence_revision").ValueKind.ShouldBe(JsonValueKind.Null, "another run's revisions do not count");
        AssertServes(second, revision: 1, "PASS");
        second.Body.GetProperty("newer_evidence_revision").GetInt32().ShouldBe(2);
        AssertServes(third, revision: 2, "PASS");
        third.Body.GetProperty("newer_evidence_revision").GetInt32().ShouldBe(3, "a shadow row does not evaluate a revision");
        AssertServes(caughtUp, revision: 3, "FAIL");
        caughtUp.Body.GetProperty("newer_evidence_revision").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task NewerEvidenceRevision_IsNullWhilePending_EvenWithFrozenRevisions()
    {
        await using var world = await StartAsync();
        var run = await SeedRunAsync(world);
        await FreezeAsync(world, run, 1);
        await FreezeAsync(world, run, 2);

        var answer = await GetAsync(world, run);

        answer.Text("status").ShouldBe("pending");
        answer.Body.GetProperty("newer_evidence_revision").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    private static void AssertServes(ApiAnswer answer, int revision, string decision)
    {
        answer.Text("status").ShouldBe("evaluated");
        answer.Body.GetProperty("evidence_revision").GetInt32().ShouldBe(revision);
        answer.Text("decision").ShouldBe(decision);
    }

    private Task FreezeAsync(World world, Guid run, int revision) =>
        FreshnessSeed.FreezeAsync(_fixture, world.Database, world.Org, run, revision);
}
