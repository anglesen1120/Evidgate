using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

// Runs whose late window has closed: a canceled run is due at once, a running run never is, and an incident whose
// capture never arrived closes after one hour as partial without context and still accepts a later capture.
public sealed partial class IncidentRecordingTests
{
    [Fact]
    public async Task Settle_UncapturedYoungerThanAnHour_IsNotSettled()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 1);
        await using var _ = world;
        var recorded = await RecordFailedRunAsync(world, 1);
        await SetIncompleteWindowAsync(world, open: false);

        (await SettleRunAsync(world)).ShouldBe(0, "a capture may still be queued for an incident younger than an hour");

        (await IncidentTextAsync(world, recorded.Incidents[0], "context_state")).ShouldBe("pending");
        (await IncidentTextAsync(world, recorded.Incidents[0], "context_settled_at")).ShouldBeNull();
        (await SettleAuditsAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task Settle_UncapturedOlderThanAnHour_ClosesPartial_AndLaterCaptureKeepsPartial()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 1);
        await using var _ = world;
        var incident = await InsertAgedUncapturedIncidentAsync(world, 0, minutesOld: 120);
        await SetIncompleteWindowAsync(world, open: false);

        (await SettleRunAsync(world)).ShouldBe(1);

        (await IncidentTextAsync(world, incident, "context_state")).ShouldBe("partial");
        var settledAt = await IncidentTextAsync(world, incident, "context_settled_at");
        settledAt.ShouldNotBeNull();
        (await IncidentTextAsync(world, incident, "content_hash")).ShouldBeNull();
        (await IncidentTextAsync(world, incident, "error_class")).ShouldBeNull();
        (await IncidentTextAsync(world, incident, "trace_artifact_id")).ShouldBeNull();
        (await IncidentTextAsync(world, incident, "dom_artifact_id")).ShouldBeNull();
        (await IncidentTextAsync(world, incident, "a11y_artifact_id")).ShouldBeNull();
        (await IncidentTextAsync(world, incident, "context_missing")).ShouldBeNull();

        (await CaptureAsync(world, incident)).ShouldBe(1, "a capture that arrives late still writes its content");

        (await IncidentTextAsync(world, incident, "content_hash")).ShouldNotBeNull();
        (await IncidentTextAsync(world, incident, "context_state")).ShouldBe("partial");
        (await IncidentTextAsync(world, incident, "context_settled_at")).ShouldBe(settledAt);
    }

    [Fact]
    public async Task Settle_CanceledRun_IsDueAtOnce()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 1);
        await using var _ = world;
        var incident = await SeedCapturableIncidentAsync(world);
        (await CaptureAsync(world, incident)).ShouldBe(1);
        await RunStateWalk.MoveAsync(fixture, world.Database, world.Plan.RunId, "canceled");

        (await SettleRunAsync(world)).ShouldBe(1, "a canceled run has no late window to wait for");

        (await IncidentTextAsync(world, incident, "context_state")).ShouldBe("partial");
        (await IncidentTextAsync(world, incident, "context_settled_at")).ShouldNotBeNull();
    }

    [Fact]
    public async Task Settle_RunningRun_IsNeverSettled()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 1);
        await using var _ = world;
        var incident = await SeedCapturableIncidentAsync(world);
        (await CaptureAsync(world, incident)).ShouldBe(1);
        await RunStateWalk.MoveAsync(fixture, world.Database, world.Plan.RunId, "running");
        await fixture.ExecuteAsync(
            world.Database,
            $"update public.run set collection_deadline_at = now() - interval '2 days', late_window_minutes = 0 "
            + $"where id = '{world.Plan.RunId:D}'");

        (await SettleRunAsync(world)).ShouldBe(0, "a live run has no window to close");

        (await IncidentTextAsync(world, incident, "context_state")).ShouldBe("pending");
        (await IncidentTextAsync(world, incident, "context_settled_at")).ShouldBeNull();
    }

    [Fact]
    public async Task Settle_CompleteRunWithZeroWindow_IsDueAfterCompletionInstant()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 1);
        await using var _ = world;
        var incident = await SeedCapturableIncidentAsync(world);
        (await CaptureAsync(world, incident)).ShouldBe(1);
        await RunStateWalk.MoveAsync(fixture, world.Database, world.Plan.RunId, "complete");
        await fixture.ExecuteAsync(
            world.Database, $"update public.run set late_window_minutes = 0 where id = '{world.Plan.RunId:D}'");
        (await fixture.ScalarAsync<bool>(
            world.Database, $"select now() > completed_at from public.run where id = '{world.Plan.RunId:D}'"))
            .ShouldBeTrue("the refusal needs the window spent, which the later transaction's clock proves");

        (await SettleRunAsync(world)).ShouldBe(1);

        (await IncidentTextAsync(world, incident, "context_state")).ShouldBe("partial");
        (await IncidentTextAsync(world, incident, "context_settled_at")).ShouldNotBeNull();
    }

    private async Task<Guid> InsertAgedUncapturedIncidentAsync(World world, int executionIndex, int minutesOld)
    {
        var attempt = await AttemptAsync(world, executionIndex, 1, "failed");
        var execution = world.Plan.Executions[executionIndex];
        var id = Guid.CreateVersion7();
        await using var owner = await OwnerScopeAsync(world);
        (await owner.ExecuteAsync(
            "insert into public.incident (id, org_id, project_id, run_id, attempt_id, case_id, case_revision_id, "
            + "execution_key, engine, created_at) "
            + "values (@id, @org_id, @project_id, @run_id, @attempt_id, @case_id, @case_revision_id, @execution_key, "
            + "'playwright', now() - (@minutes * interval '1 minute'))",
            ("id", id), ("org_id", world.Org), ("project_id", world.Project), ("run_id", world.Plan.RunId),
            ("attempt_id", attempt), ("case_id", execution.CaseId), ("case_revision_id", execution.CaseRevisionId),
            ("execution_key", execution.ExecutionKey), ("minutes", minutesOld))).ShouldBe(1);
        await owner.CommitAsync();
        return id;
    }
}
