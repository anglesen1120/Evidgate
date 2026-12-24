using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    [Fact]
    public async Task StabilityCheck_Returns200Shape_SecondCallChangedFalse_WritesOneAuditPerCall()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "check-shape");
        await SetScriptStateAsync(world, script.ScriptId, "active");
        var run = (await QueueRunsAsync(world, script, reader, 1, green: false)).Single();

        var first = await StabilityCheckAsync(world, script.ScriptId);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        first.Body.EnumerateObject().Select(member => member.Name).OrderBy(name => name, StringComparer.Ordinal)
            .ShouldBe(["changed", "runs", "signal", "state"]);
        first.Text("state").ShouldBe("flaky");
        first.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
        first.Text("signal").ShouldBe("unstable");
        var runs = first.Body.GetProperty("runs");
        runs.GetArrayLength().ShouldBe(1);
        var evidence = runs[0];
        evidence.GetProperty("run_id").GetGuid().ShouldBe(run);
        evidence.GetProperty("outcome").GetString().ShouldBe("red");
        evidence.GetProperty("run_origin").GetString().ShouldBe("ci");
        evidence.GetProperty("script_revision_hash").GetString().ShouldBe(script.ContentHash);
        evidence.GetProperty("test_commit").GetString().ShouldBe("abcdef0");
        evidence.GetProperty("environment_revision_id").GetGuid().ShouldBe(script.Env.EnvironmentRevisionId);
        evidence.GetProperty("attempt_no").GetInt32().ShouldBe(1);
        evidence.GetProperty("finished_at").GetDateTimeOffset().ShouldBe(script.ApprovedAt.AddMinutes(5));
        (await AuditCountAsync(world, "authoring.script.stability", script.ScriptId)).ShouldBe(1);
        (await AuditActorAsync(world, "authoring.script.stability", script.ScriptId)).ShouldStartWith("user|");

        var second = await StabilityCheckAsync(world, script.ScriptId);
        second.Status.ShouldBe(HttpStatusCode.OK, second.ErrorMessage);
        second.Text("state").ShouldBe("flaky");
        second.Body.GetProperty("changed").GetBoolean().ShouldBeFalse();
        second.Text("signal").ShouldBe("unstable");
        second.Body.GetProperty("runs").GetArrayLength().ShouldBe(1);
        (await ScriptStateAsync(world, script.ScriptId)).ShouldBe("flaky");
        (await ScriptVersionAsync(world, script.ScriptId)).ShouldBe(3);
        (await AuditCountAsync(world, "authoring.script.stability", script.ScriptId)).ShouldBe(2);
    }

    [Fact]
    public async Task StabilityCheck_RetryGreenOnActiveBecomesFlaky_AndThreeGreensOnOneBuildReactivates()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "cycle");
        _ = await QueueRunsAsync(world, script, reader, 3, startMinute: 5);

        var activated = await StabilityCheckAsync(world, script.ScriptId);
        activated.Status.ShouldBe(HttpStatusCode.OK, activated.ErrorMessage);
        activated.Text("state").ShouldBe("active");
        activated.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
        activated.Text("signal").ShouldBe("stable");

        _ = await QueueRunAsync(
            world, script, reader, finishedAt: script.ApprovedAt.AddMinutes(8), passedFirst: 0, passedLater: 1);
        var flaked = await StabilityCheckAsync(world, script.ScriptId);
        flaked.Status.ShouldBe(HttpStatusCode.OK, flaked.ErrorMessage);
        flaked.Text("state").ShouldBe("flaky");
        flaked.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
        flaked.Text("signal").ShouldBe("unstable");
        flaked.Body.GetProperty("runs").EnumerateArray().First()
            .GetProperty("outcome").GetString().ShouldBe("retry_green");

        _ = await QueueRunsAsync(world, script, reader, 3, startMinute: 9);
        var reactivated = await StabilityCheckAsync(world, script.ScriptId);
        reactivated.Status.ShouldBe(HttpStatusCode.OK, reactivated.ErrorMessage);
        reactivated.Text("state").ShouldBe("active");
        reactivated.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
        reactivated.Text("signal").ShouldBe("stable");
        (await ScriptStateAsync(world, script.ScriptId)).ShouldBe("active");
        (await AuditCountAsync(world, "authoring.script.stability", script.ScriptId)).ShouldBe(3);
    }

    [Fact]
    public async Task Retire_OnlyFlakyRetires_DraftActiveConflict_BadReason422_AndReplayWritesNone()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        await AssertRetireRefusesDraftAndActiveAsync(world, reader);
        var flaky = await SeedStabilityScriptAsync(world, "retire-flaky");
        await SetScriptStateAsync(world, flaky.ScriptId, "active");
        await SetScriptStateAsync(world, flaky.ScriptId, "flaky");
        var flakyVersion = await ScriptVersionAsync(world, flaky.ScriptId);
        await AssertRetireBodyRefusalsAsync(world, flaky.ScriptId, flakyVersion);

        const string key = "retire-replay-key";
        var retired = await RetireScriptRequestAsync(world, flaky.ScriptId, new { reason = "withdrawn" }, key);
        retired.Status.ShouldBe(HttpStatusCode.OK, retired.ErrorMessage);
        retired.Text("state").ShouldBe("retired");
        retired.Body.GetProperty("changed").GetBoolean().ShouldBeTrue();
        (await ScriptStateAsync(world, flaky.ScriptId)).ShouldBe("retired");
        (await ScriptVersionAsync(world, flaky.ScriptId)).ShouldBe(flakyVersion + 1);
        (await AuditCountAsync(world, "authoring.script.retire", flaky.ScriptId)).ShouldBe(1);
        var retireReason = await _fixture.ScalarAsync<string>(
            world.Database, $"select retire_reason from public.generated_script where id = '{flaky.ScriptId:D}'");
        retireReason.ShouldBe("withdrawn");

        var replay = await RetireScriptRequestAsync(world, flaky.ScriptId, new { reason = "withdrawn" }, key);
        replay.Status.ShouldBe(HttpStatusCode.OK, replay.ErrorMessage);
        replay.Body.GetRawText().ShouldBe(retired.Body.GetRawText());
        (await AuditCountAsync(world, "authoring.script.retire", flaky.ScriptId)).ShouldBe(1);

        var again = await RetireScriptRequestAsync(world, flaky.ScriptId, new { reason = "superseded" });
        again.Status.ShouldBe(HttpStatusCode.OK, again.ErrorMessage);
        again.Text("state").ShouldBe("retired");
        again.Body.GetProperty("changed").GetBoolean().ShouldBeFalse();
        (await AuditCountAsync(world, "authoring.script.retire", flaky.ScriptId)).ShouldBe(1);
        (await ScriptVersionAsync(world, flaky.ScriptId)).ShouldBe(flakyVersion + 1);
    }

    private async Task AssertRetireRefusesDraftAndActiveAsync(World world, StabilityFactsReader reader)
    {
        var draft = await SeedStabilityScriptAsync(world, "retire-draft");
        var draftRefused = await RetireScriptRequestAsync(world, draft.ScriptId);
        draftRefused.Status.ShouldBe(HttpStatusCode.Conflict, draftRefused.ErrorMessage);
        draftRefused.ErrorCode.ShouldBe("invalid_transition");
        (await ScriptStateAsync(world, draft.ScriptId)).ShouldBe("draft");

        var active = await SeedStabilityScriptAsync(world, "retire-active");
        _ = await QueueRunsAsync(world, active, reader, 3, startMinute: 4);
        var activated = await ActivateScriptAsync(world, active.ScriptId);
        activated.Status.ShouldBe(HttpStatusCode.OK, activated.ErrorMessage);
        var activeRefused = await RetireScriptRequestAsync(world, active.ScriptId);
        activeRefused.Status.ShouldBe(HttpStatusCode.Conflict, activeRefused.ErrorMessage);
        activeRefused.ErrorCode.ShouldBe("invalid_transition");
        (await ScriptStateAsync(world, active.ScriptId)).ShouldBe("active");
    }

    private async Task AssertRetireBodyRefusalsAsync(World world, Guid scriptId, int version)
    {
        var badReason = await RetireScriptRequestAsync(world, scriptId, new { reason = "just_because" });
        badReason.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, badReason.ErrorMessage);
        badReason.ErrorCode.ShouldBe("request_invalid");
        badReason.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/reason" && detail.GetProperty("reason").GetString() == "value_invalid");
        var missingReason = await RetireScriptRequestAsync(world, scriptId, new { });
        missingReason.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, missingReason.ErrorMessage);
        SingleDetailReason(missingReason).ShouldBe("required");
        (await ScriptStateAsync(world, scriptId)).ShouldBe("flaky");
        (await ScriptVersionAsync(world, scriptId)).ShouldBe(version);
    }

    [Fact]
    public async Task Retire_LaterRunIsEvidenceExcludedScriptRetired_AndStateStaysUnchanged()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var flaky = await SeedStabilityScriptAsync(world, "retire-late");
        await SetScriptStateAsync(world, flaky.ScriptId, "active");
        await SetScriptStateAsync(world, flaky.ScriptId, "flaky");
        var retired = await RetireScriptRequestAsync(world, flaky.ScriptId);
        retired.Status.ShouldBe(HttpStatusCode.OK, retired.ErrorMessage);
        var versionAfterRetire = await ScriptVersionAsync(world, flaky.ScriptId);

        var lateRun = (await QueueRunsAsync(world, flaky, reader, 1, startMinute: 20)).Single();
        var check = await StabilityCheckAsync(world, flaky.ScriptId);
        check.Status.ShouldBe(HttpStatusCode.OK, check.ErrorMessage);
        check.Text("state").ShouldBe("retired");
        check.Body.GetProperty("changed").GetBoolean().ShouldBeFalse();
        var run = check.Body.GetProperty("runs").EnumerateArray().Single();
        run.GetProperty("run_id").GetGuid().ShouldBe(lateRun);
        run.GetProperty("outcome").GetString().ShouldBe("excluded");
        run.GetProperty("reason").GetString().ShouldBe("script_retired");

        (await ScriptStateAsync(world, flaky.ScriptId)).ShouldBe("retired");
        (await ScriptVersionAsync(world, flaky.ScriptId)).ShouldBe(versionAfterRetire);
        (await StabilityPendingCountAsync(world, flaky.ScriptId)).ShouldBe(0);
        (await StabilityEvidenceCountAsync(world, flaky.ScriptId)).ShouldBe(1);
        var stored = await _fixture.ScalarAsync<string>(
            world.Database,
            $"select outcome || '|' || reason from public.generated_script_run where script_id = '{flaky.ScriptId:D}' and run_id = '{lateRun:D}'");
        stored.ShouldBe("excluded|script_retired");
    }
}
