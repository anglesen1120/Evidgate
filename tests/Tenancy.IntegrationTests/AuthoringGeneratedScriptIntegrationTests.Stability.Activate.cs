using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    [Fact]
    public async Task StabilityActivate_ThreeGreenCiRunsOfOneBuild_ActivatesOnceAuditsOnceAndReplaysWithoutWriting()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "activate");
        _ = await QueueRunsAsync(world, script, reader, 3);

        const string key = "activate-replay-key";
        var first = await ActivateScriptAsync(world, script.ScriptId, key: key);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        first.Text("state").ShouldBe("active");
        first.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
        (await ScriptStateAsync(world, script.ScriptId)).ShouldBe("active");
        (await ScriptVersionAsync(world, script.ScriptId)).ShouldBe(2);
        (await AuditCountAsync(world, "authoring.script.activate", script.ScriptId)).ShouldBe(1);
        (await StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(3);
        (await StabilityPendingCountAsync(world, script.ScriptId)).ShouldBe(0);

        var replay = await ActivateScriptAsync(world, script.ScriptId, ifMatch: "\"1\"", key: key);
        replay.Status.ShouldBe(HttpStatusCode.OK, replay.ErrorMessage);
        replay.Text("state").ShouldBe("active");
        replay.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
        (await AuditCountAsync(world, "authoring.script.activate", script.ScriptId)).ShouldBe(1);

        var again = await ActivateScriptAsync(world, script.ScriptId, ifMatch: "\"2\"");
        again.Status.ShouldBe(HttpStatusCode.OK, again.ErrorMessage);
        again.Text("state").ShouldBe("active");
        again.Body.GetProperty("changed").GetBoolean().ShouldBeFalse();
        (await AuditCountAsync(world, "authoring.script.activate", script.ScriptId)).ShouldBe(1);
        (await AuditCountAsync(world, "authoring.script.stability", script.ScriptId)).ShouldBe(0);
    }

    [Fact]
    public async Task StabilityActivate_TwoGreensOrTwoBuilds_ConflictsWithStabilityInsufficientAndStaysDraft()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var twoGreens = await SeedStabilityScriptAsync(world, "two-greens");
        _ = await QueueRunsAsync(world, twoGreens, reader, 2);
        var few = await ActivateScriptAsync(world, twoGreens.ScriptId);
        AssertInsufficient(few, "green_runs_missing", 2);
        await AssertStayedDraftAsync(world, twoGreens.ScriptId);

        var twoBuilds = await SeedStabilityScriptAsync(world, "two-builds");
        _ = await QueueRunsAsync(world, twoBuilds, reader, 2, componentsJson: """{"web":"1.0"}""");
        _ = await QueueRunsAsync(world, twoBuilds, reader, 1, componentsJson: """{"web":"2.0"}""", startMinute: 9);
        var mixed = await ActivateScriptAsync(world, twoBuilds.ScriptId);
        AssertInsufficient(mixed, "green_runs_missing", 2);
        await AssertStayedDraftAsync(world, twoBuilds.ScriptId);

        // Positive control: one more green of either build completes a streak of three and activates.
        _ = await QueueRunsAsync(world, twoBuilds, reader, 1, componentsJson: """{"web":"1.0"}""", startMinute: 12);
        var ok = await ActivateScriptAsync(world, twoBuilds.ScriptId);
        ok.Status.ShouldBe(HttpStatusCode.OK, ok.ErrorMessage);
        ok.Text("state").ShouldBe("active");
        ok.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task StabilityActivate_StaleIfMatchRetiredAndUnapproved_Answer412AndClosed409s()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var ready = await SeedStabilityScriptAsync(world, "stale");
        _ = await QueueRunsAsync(world, ready, reader, 3);

        var stale = await ActivateScriptAsync(world, ready.ScriptId, ifMatch: "\"9\"");
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed, stale.ErrorMessage);
        stale.ErrorCode.ShouldBe("precondition_failed");
        await AssertStayedDraftAsync(world, ready.ScriptId);
        (await StabilityEvidenceCountAsync(world, ready.ScriptId)).ShouldBe(0, "a failed activation rolls the refresh back");
        (await StabilityPendingCountAsync(world, ready.ScriptId)).ShouldBe(3);

        var ok = await ActivateScriptAsync(world, ready.ScriptId, ifMatch: "\"1\"");
        ok.Status.ShouldBe(HttpStatusCode.OK, ok.ErrorMessage);
        ok.Text("state").ShouldBe("active");

        var retired = await SeedStabilityScriptAsync(world, "retired");
        var retiredVersion = await RetireScriptAsync(world, retired.ScriptId);
        var refused = await ActivateScriptAsync(world, retired.ScriptId, ifMatch: Version(retiredVersion));
        refused.Status.ShouldBe(HttpStatusCode.Conflict, refused.ErrorMessage);
        refused.ErrorCode.ShouldBe("invalid_transition");
        (await ScriptStateAsync(world, retired.ScriptId)).ShouldBe("retired");

        var env = await SeedStabilityEnvAsync(world);
        var registered = await RegisterBoundScriptAsync(world, env.ManualCaseId, "stab-unapproved");
        var unapproved = await ActivateScriptAsync(world, registered.ScriptId);
        AssertInsufficient(unapproved, "approval_missing", 0);
        await AssertStayedDraftAsync(world, registered.ScriptId);
        (await AuditCountAsync(world, "authoring.script.activate", registered.ScriptId)).ShouldBe(0);
        (await AuditCountAsync(world, "authoring.script.activate", retired.ScriptId)).ShouldBe(0);
    }

    private async Task AssertStayedDraftAsync(World world, Guid scriptId)
    {
        (await ScriptStateAsync(world, scriptId)).ShouldBe("draft");
        (await ScriptVersionAsync(world, scriptId)).ShouldBe(1);
        (await AuditCountAsync(world, "authoring.script.activate", scriptId)).ShouldBe(0);
    }
}
