using Evidgate.Modules.Orchestrator.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class AuthoringGeneratedScriptIntegrationTests
{
    [Fact]
    public async Task StabilityRefresh_SameRunTwice_ProjectsOneRowAndOneTransition()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "twice");
        await SetScriptStateAsync(world, script.ScriptId, "active");
        var run = await QueueRunAsync(world, script, reader, passedFirst: 0);

        var first = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        first.PreviousState.ShouldBe("active");
        first.State.ShouldBe("flaky");
        first.PreviousVersion.ShouldBe(2);
        first.Version.ShouldBe(3);
        first.Projected.ShouldBe(1);
        first.Signal.ShouldBe("unstable");
        first.Greens.ShouldBe(0);
        first.Approved.ShouldBeTrue();
        first.UnboundCount.ShouldBe(0);

        var second = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        second.PreviousState.ShouldBe("flaky");
        second.State.ShouldBe("flaky");
        second.PreviousVersion.ShouldBe(3);
        second.Version.ShouldBe(3);
        second.Projected.ShouldBe(0);

        // The same evidence revision queued again writes no second row and moves nothing.
        await SeedPendingAsync(world, script.ScriptId, run);
        var third = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        third.State.ShouldBe("flaky");
        third.Version.ShouldBe(3);

        (await StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(1);
        (await StabilityPendingCountAsync(world, script.ScriptId)).ShouldBe(0);
        (await ScriptStateAsync(world, script.ScriptId)).ShouldBe("flaky");
        (await ScriptVersionAsync(world, script.ScriptId)).ShouldBe(3);
    }

    [Fact]
    public async Task StabilityRefresh_TwoConnectionsAtOnce_ProjectsOneRowAndOneTransition()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "race");
        await SetScriptStateAsync(world, script.ScriptId, "active");
        _ = await QueueRunAsync(world, script, reader, passedFirst: 0);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        reader.Gate = async () =>
        {
            entered.TrySetResult();
#pragma warning disable VSTHRD003 // the test body completes this gate after the waiter is observed
            await release.Task;
#pragma warning restore VSTHRD003
        };

        var holderPid = 0;
        var first = Task.Run(() => RefreshStabilityAsync(world, script.ScriptId, onOpen: pid => holderPid = pid), Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Token);
        var blocker = holderPid;
        blocker.ShouldBeGreaterThan(0);
        var second = Task.Run(() => RefreshStabilityAsync(world, script.ScriptId), Token);
        await WaitForLockWaiterAsync(world, blocker);
        release.SetResult();

        var outcomes = await Task.WhenAll(first, second);
        outcomes.All(outcome => outcome is not null).ShouldBeTrue();
        outcomes.Count(outcome => outcome is { } result && result.State != result.PreviousState).ShouldBe(1);
        outcomes.All(outcome => outcome is { State: "flaky", Version: 3 }).ShouldBeTrue();
        outcomes.Count(outcome => outcome is { PreviousState: "active" }).ShouldBe(1);

        (await StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(1);
        (await StabilityPendingCountAsync(world, script.ScriptId)).ShouldBe(0);
        (await ScriptStateAsync(world, script.ScriptId)).ShouldBe("flaky");
        (await ScriptVersionAsync(world, script.ScriptId)).ShouldBe(3);
    }

    [Fact]
    public async Task StabilityRefresh_RetiredScriptDrainsPendingAndKeepsState()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "retired");
        _ = await RetireScriptAsync(world, script.ScriptId);
        var version = await ScriptVersionAsync(world, script.ScriptId);
        _ = await QueueRunAsync(world, script, reader);

        var outcome = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        outcome.PreviousState.ShouldBe("retired");
        outcome.State.ShouldBe("retired");
        outcome.PreviousVersion.ShouldBe(version);
        outcome.Version.ShouldBe(version);
        outcome.Projected.ShouldBe(1);
        outcome.Greens.ShouldBe(0);
        outcome.Signal.ShouldBe("no_evidence");

        (await StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(1);
        (await StabilityPendingCountAsync(world, script.ScriptId)).ShouldBe(0);
        (await ScriptStateAsync(world, script.ScriptId)).ShouldBe("retired");
        (await ScriptVersionAsync(world, script.ScriptId)).ShouldBe(version);
        var reason = await _fixture.ScalarAsync<string>(
            world.Database,
            $"select reason from public.generated_script_run where script_id = '{script.ScriptId:D}'");
        reason.ShouldBe("script_retired");
    }

    [Fact]
    public async Task StabilityRefresh_NotFinalRunStaysPendingWithNewerCheckedAt()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "pending");
        var run = await SeedStabilityRunAsync(world, script.Env.EnvironmentRevisionId);
        var old = DateTimeOffset.UtcNow.AddHours(-1);
        await SeedPinAsync(world, script.ScriptId, script.ContentHash, run, old);
        reader.Facts[run] = new ScriptRunFacts(
            run, false, null, 0, null, "ci", "abcdef0", script.Env.EnvironmentRevisionId, "{}",
            script.Env.CaseRevisionId, 0, 0, 0, 0, null);

        var outcome = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        outcome.PreviousState.ShouldBe("draft");
        outcome.State.ShouldBe("draft");
        outcome.Version.ShouldBe(1);
        outcome.Projected.ShouldBe(0);

        (await StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(0);
        (await StabilityPendingCountAsync(world, script.ScriptId)).ShouldBe(1);
        var checkedAt = await _fixture.ScalarAsync<DateTime>(
            world.Database,
            $"select checked_at from public.script_run_pending where script_id = '{script.ScriptId:D}' and run_id = '{run:D}'");
        checkedAt.ShouldBeGreaterThan(old.UtcDateTime);
    }

    [Fact]
    public async Task StabilityRefresh_CanceledRunDeletesPendingWithoutRow()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "canceled");
        var run = await SeedStabilityRunAsync(world, script.Env.EnvironmentRevisionId);
        await SeedPinAsync(world, script.ScriptId, script.ContentHash, run);
        reader.Facts[run] = new ScriptRunFacts(
            run, true, null, 0, null, "ci", "abcdef0", script.Env.EnvironmentRevisionId, """{"web":"1.0"}""",
            script.Env.CaseRevisionId, 1, 1, 1, 0, 1);

        var outcome = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        outcome.State.ShouldBe("draft");
        outcome.Version.ShouldBe(1);
        outcome.Projected.ShouldBe(0);

        (await StabilityPendingCountAsync(world, script.ScriptId)).ShouldBe(0);
        (await StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(0);
    }

    [Fact]
    public async Task StabilityRefresh_GreenThenLateRedRevisionEndsFlaky()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "late-red");
        var finish = script.ApprovedAt.AddMinutes(5);
        _ = await QueueRunAsync(world, script, reader, finishedAt: finish);
        _ = await QueueRunAsync(world, script, reader, finishedAt: finish.AddMinutes(1));
        var newest = await QueueRunAsync(world, script, reader, finishedAt: finish.AddMinutes(2));

        var first = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        first.State.ShouldBe("active");
        first.Version.ShouldBe(2);
        first.Greens.ShouldBe(3);
        first.Signal.ShouldBe("stable");

        var lateRevision = await SeedEvidenceRevisionAsync(world, newest, 2);
        await SeedPendingAsync(world, script.ScriptId, newest);
        reader.Facts[newest] = FactsFor(
            newest, lateRevision, 2, script, finish.AddMinutes(2), passedFirst: 0, passedLater: 0);

        var second = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        second.PreviousState.ShouldBe("active");
        second.State.ShouldBe("flaky");
        second.PreviousVersion.ShouldBe(2);
        second.Version.ShouldBe(3);
        second.Signal.ShouldBe("unstable");
        second.Greens.ShouldBe(0);
        second.Projected.ShouldBe(1);

        (await StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(4);
        (await StabilityPendingCountAsync(world, script.ScriptId)).ShouldBe(0);
    }

    [Fact]
    public async Task StabilityRefresh_OnlyAResultRecordedAfterActivationMakesTheScriptFlaky()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "known-at");
        var finish = script.ApprovedAt.AddMinutes(5);
        var oldRed = await QueueRunAsync(world, script, reader, finishedAt: finish, passedFirst: 0);
        _ = await QueueRunAsync(world, script, reader, finishedAt: finish.AddMinutes(1));
        _ = await QueueRunAsync(world, script, reader, finishedAt: finish.AddMinutes(2));
        var third = await QueueRunAsync(world, script, reader, finishedAt: finish.AddMinutes(3));
        (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull().State.ShouldBe("active");

        // A red the activation already knew, judged again by a newer evidence revision, changes nothing.
        var oldRevision = await SeedEvidenceRevisionAsync(world, oldRed, 2);
        await SeedPendingAsync(world, script.ScriptId, oldRed);
        reader.Facts[oldRed] = FactsFor(oldRed, oldRevision, 2, script, finish, passedFirst: 0, passedLater: 0);
        (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull().State.ShouldBe("active");

        // An activating run that turns red later does, although a green run finished after it.
        _ = await QueueRunAsync(world, script, reader, finishedAt: finish.AddMinutes(4));
        (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull().State.ShouldBe("active");
        var lateRevision = await SeedEvidenceRevisionAsync(world, third, 2);
        await SeedPendingAsync(world, script.ScriptId, third);
        reader.Facts[third] = FactsFor(
            third, lateRevision, 2, script, finish.AddMinutes(3), passedFirst: 0, passedLater: 0);
        (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull().State.ShouldBe("flaky");
    }

    [Fact]
    public async Task StabilityRefresh_ARunRedAgainAfterItsOwnGreenResultMakesTheScriptFlaky()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "red-again");
        var finish = script.ApprovedAt.AddMinutes(5);
        _ = await QueueRunAsync(world, script, reader, finishedAt: finish);
        _ = await QueueRunAsync(world, script, reader, finishedAt: finish.AddMinutes(1));
        var run = await QueueRunAsync(world, script, reader, finishedAt: finish.AddMinutes(2), passedFirst: 0);
        (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull().State.ShouldBe("draft");

        var greenRevision = await SeedEvidenceRevisionAsync(world, run, 2);
        await SeedPendingAsync(world, script.ScriptId, run);
        reader.Facts[run] = FactsFor(run, greenRevision, 2, script, finish.AddMinutes(2));
        (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull().State.ShouldBe("active");

        var redRevision = await SeedEvidenceRevisionAsync(world, run, 3);
        await SeedPendingAsync(world, script.ScriptId, run);
        reader.Facts[run] = FactsFor(run, redRevision, 3, script, finish.AddMinutes(2), passedFirst: 0);
        (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull().State.ShouldBe("flaky");
    }

    [Fact]
    public async Task StabilityRefresh_IncompleteThenCompleteGreenCountsOnce()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "incomplete");
        var finish = script.ApprovedAt.AddMinutes(5);
        var firstRun = await QueueRunAsync(world, script, reader, finishedAt: finish, componentsJson: "{}");
        var secondRun = await QueueRunAsync(world, script, reader, finishedAt: finish.AddMinutes(1), componentsJson: "{}");

        var first = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        first.State.ShouldBe("draft");
        first.Projected.ShouldBe(2);
        first.Greens.ShouldBe(0);
        first.Signal.ShouldBe("no_evidence");
        (await StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(2);

        var firstComplete = await SeedEvidenceRevisionAsync(world, firstRun, 2);
        var secondComplete = await SeedEvidenceRevisionAsync(world, secondRun, 2);
        await SeedPendingAsync(world, script.ScriptId, firstRun);
        await SeedPendingAsync(world, script.ScriptId, secondRun);
        reader.Facts[firstRun] = FactsFor(firstRun, firstComplete, 2, script, finish);
        reader.Facts[secondRun] = FactsFor(secondRun, secondComplete, 2, script, finish.AddMinutes(1));

        var second = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        second.State.ShouldBe("draft");
        second.Greens.ShouldBe(2, "two runs count once each, not once per evidence revision");
        second.Signal.ShouldBe("insufficient");
        (await StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(4);

        _ = await QueueRunAsync(world, script, reader, finishedAt: finish.AddMinutes(2));
        var third = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        third.State.ShouldBe("active");
        third.Greens.ShouldBe(3);
        third.Signal.ShouldBe("stable");
        third.Version.ShouldBe(2);
        (await StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(5);
    }

    [Fact]
    public async Task StabilityRefresh_WrongOrderProjectionsEndInSameState()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var env = await SeedStabilityEnvAsync(world);
        var scriptA = await ApproveStabilityScriptAsync(world, env, "order-a");
        var scriptB = await ApproveStabilityScriptAsync(world, env, "order-b");
        await SetScriptStateAsync(world, scriptA.ScriptId, "active");
        await SetScriptStateAsync(world, scriptB.ScriptId, "active");
        var passing = new[] { true, false, true, true, true };
        var baseStamp = DateTimeOffset.UtcNow.AddHours(1);
        for (var i = 0; i < passing.Length; i++)
        {
            _ = await QueueRunAsync(
                world, scriptA, reader,
                checkedAt: baseStamp.AddMinutes(i),
                finishedAt: scriptA.ApprovedAt.AddMinutes(5 + i),
                passedFirst: passing[i] ? 1 : 0);
            _ = await QueueRunAsync(
                world, scriptB, reader,
                checkedAt: baseStamp.AddMinutes(passing.Length - 1 - i),
                finishedAt: scriptB.ApprovedAt.AddMinutes(5 + i),
                passedFirst: passing[i] ? 1 : 0);
        }

        var a = (await RefreshStabilityAsync(world, scriptA.ScriptId)).ShouldNotBeNull();
        var b = (await RefreshStabilityAsync(world, scriptB.ScriptId)).ShouldNotBeNull();
        a.State.ShouldBe("active");
        b.State.ShouldBe("active");
        a.Signal.ShouldBe("stable");
        b.Signal.ShouldBe("stable");
        a.Greens.ShouldBe(3);
        b.Greens.ShouldBe(3);
        a.Version.ShouldBe(2);
        b.Version.ShouldBe(2);
        a.Projected.ShouldBe(5);
        b.Projected.ShouldBe(5);
    }

    [Fact]
    public async Task StabilityRefresh_RunWithoutPin_IsExcludedAndWritesNoEvidence()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "no-pin");
        var run = await SeedStabilityRunAsync(world, script.Env.EnvironmentRevisionId);
        var revision = await SeedEvidenceRevisionAsync(world, run, 1);
        reader.Facts[run] = FactsFor(run, revision, 1, script);

        var outcome = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        outcome.State.ShouldBe("draft");
        outcome.Projected.ShouldBe(0);
        outcome.Greens.ShouldBe(0);
        outcome.Signal.ShouldBe("no_evidence");
        (await StabilityEvidenceCountAsync(world, script.ScriptId)).ShouldBe(0);
        (await StabilityPendingCountAsync(world, script.ScriptId)).ShouldBe(0);
    }
    [Fact]
    public async Task StabilityRefresh_DraftWithUnboundStepDoesNotActivate()
    {
        var reader = new StabilityFactsReader();
        await using var world = await StartStabilityWorldAsync(reader);
        var script = await SeedStabilityScriptAsync(world, "unbound");
        await _fixture.ExecuteAsync(
            world.Database,
            $"update public.generated_script set unbound_count = 1 where id = '{script.ScriptId:D}'");
        var finish = script.ApprovedAt.AddMinutes(5);
        for (var i = 0; i < 3; i++)
        {
            _ = await QueueRunAsync(world, script, reader, finishedAt: finish.AddMinutes(i));
        }

        var outcome = (await RefreshStabilityAsync(world, script.ScriptId)).ShouldNotBeNull();
        outcome.State.ShouldBe("draft");
        outcome.Approved.ShouldBeTrue();
        outcome.UnboundCount.ShouldBe(1);
        outcome.Greens.ShouldBe(3);
        // The update above is the one write of the row: the refresh itself changes nothing.
        outcome.Version.ShouldBe(2);
        (await ScriptStateAsync(world, script.ScriptId)).ShouldBe("draft");
    }
}
