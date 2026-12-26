using Evidgate.Modules.Healing.Application;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

// A run whose freeze is refused for good closes its day-old incidents without new links, a refusal that passes does
// not, and a settle of an incident labelled test_drift asks for one locator proposal.
public sealed partial class IncidentRecordingTests
{
    private sealed record RefusedScenario(DedicatedDatabase Owned, World World, Guid Incident, string[] Captured);

    [Fact]
    public async Task Handler_RefusedRun_YoungerThanADay_StaysPending()
    {
        var scenario = await SeedRefusedScenarioAsync(hoursOld: 23);
        await using var owned = scenario.Owned;
        await using var world = scenario.World;
        var sink = new EventLogSink();

        await FireSettleAsync(world, logger: sink);

        (await IncidentTextAsync(world, scenario.Incident, "context_state")).ShouldBe("pending");
        (await IncidentTextAsync(world, scenario.Incident, "context_settled_at")).ShouldBeNull();
        (await IncidentMissingAsync(world, scenario.Incident)).ShouldBe(scenario.Captured);
        sink.Entries.Count(entry => entry.Id.Id == 8653).ShouldBe(1);
        sink.Entries.Count(entry => entry.Id.Id == 8654).ShouldBe(0);
    }

    [Fact]
    public async Task Handler_RefusedRun_OlderThanADay_ClosesPartialWithoutLinks_AndIsNotPickedAgain()
    {
        var scenario = await SeedRefusedScenarioAsync(hoursOld: 25);
        await using var owned = scenario.Owned;
        await using var world = scenario.World;
        var incident = scenario.Incident;
        var late = await SeedUnboundTraceAsync(world);
        var first = new EventLogSink();

        await FireSettleAsync(world, logger: first);

        (await IncidentTextAsync(world, incident, "context_state")).ShouldBe("partial");
        (await IncidentMissingAsync(world, incident))
            .ShouldBe([.. scenario.Captured.Append("freeze_refused").Order(StringComparer.Ordinal)]);
        (await IncidentTextAsync(world, incident, "trace_artifact_id")).ShouldBeNull();
        (await ArtifactAttemptAsync(world, late)).ShouldBeNull("the refused freeze binds nothing");
        (await IncidentSettleAuditsAsync(world, incident)).ShouldBe(1);
        first.Entries.Count(entry => entry.Id.Id == 8654).ShouldBe(1);
        first.Entries.Count(entry => entry.Id.Id == 8653).ShouldBe(0);

        var settledAt = await IncidentTextAsync(world, incident, "context_settled_at");
        var second = new EventLogSink();
        await FireSettleAsync(world, logger: second);

        second.Entries.Count(entry => entry.Id.Id is 8653 or 8654).ShouldBe(0, "the run is no longer picked");
        (await IncidentTextAsync(world, incident, "context_settled_at")).ShouldBe(settledAt);
        (await IncidentSettleAuditsAsync(world, incident)).ShouldBe(1);
    }

    [Fact]
    public async Task Handler_RefusalThatPasses_OnAnOldIncident_SettlesWithItsLinks()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 1);
        await using var _ = world;
        var incident = await SeedCapturedForRunsAsync(world);
        var late = await SeedUnboundTraceAsync(world);
        await SetIncompleteWindowAsync(world, open: false);
        await AgeIncidentAsync(world, incident, hoursOld: 25);
        // The first freeze update changes no row, as when a file changes under it; the sequence survives the rollback.
        await fixture.ExecuteAsync(
            world.Database,
            """
            create sequence public.freeze_skip_once;
            grant usage on sequence public.freeze_skip_once to evidgate_app;
            create function public.freeze_skip_once() returns trigger language plpgsql as $$
            begin
              if nextval('public.freeze_skip_once') = 1 then
                return null;
              end if;
              return new;
            end
            $$;
            create trigger freeze_skip_once before update of attempt_id on public.artifact
              for each row execute function public.freeze_skip_once();
            """);
        var sink = new EventLogSink();

        await FireSettleAsync(world, logger: sink);

        (await IncidentTextAsync(world, incident, "trace_artifact_id")).ShouldBe(late.ToString("D"));
        (await IncidentMissingAsync(world, incident)).ShouldNotContain("freeze_refused");
        sink.Entries.Count(entry => entry.Id.Id is 8653 or 8654).ShouldBe(0);
    }

    [Fact]
    public async Task Settle_TestDriftIncident_QueuesOneGeneration_OtherLabelsNone()
    {
        await using var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 3);
        await using var _ = world;
        var recorded = await RecordFailedRunAsync(world, 3);
        foreach (var id in recorded.Incidents)
        {
            (await CaptureAsync(world, id)).ShouldBe(1);
        }

        var drift = recorded.Incidents[0];
        await InsertLabelAsync(world, drift, "test_drift");
        var replaced = await InsertLabelAsync(world, recorded.Incidents[1], "test_drift");
        await InsertLabelAsync(world, recorded.Incidents[1], "environment", replaces: replaced);
        await SetIncompleteWindowAsync(world, open: false);

        (await SettleRunAsync(world)).ShouldBe(3);
        (await SettleRunAsync(world)).ShouldBe(0);

        (await CountAsync(world, "task", $"task_type = '{IncidentTasks.GenerateCandidates}'")).ShouldBe(1);
        (await CountAsync(
            world, "task",
            $"task_type = '{IncidentTasks.GenerateCandidates}' "
            + $"and idempotency_key = '{IncidentTasks.SettledGenerationKey(world.Org, drift)}' "
            + $"and payload->>'org_id' = '{world.Org:D}' and payload->>'project_id' = '{world.Project:D}' "
            + $"and payload->>'incident_id' = '{drift:D}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Guard_FreezeRefused_IsAcceptedOnlyOnceAndWithoutANewLink()
    {
        var guard = await SeedGuardWorldAsync();
        await using var owned = guard.Owned;
        await using var world = guard.World;
        var incident = guard.Incidents[0];
        string Settle(string missing, string link = "") => Update(
            incident,
            $"context_state = 'partial', context_settled_at = now(), {link}context_missing = '{missing}'::jsonb");
        var accepted = Settle("""["a11y_absent","dom_absent","freeze_refused","trace_absent"]""");

        (await RunGuardRowAsync(guard, app: true, accepted)).ShouldBe(1);
        (await RunGuardRowAsync(guard, app: false, accepted)).ShouldBe(1);

        GuardRefusal[] refused =
        [
            new(
                "refusal named twice",
                Settle("""["a11y_absent","dom_absent","freeze_refused","freeze_refused","trace_absent"]"""),
                "incident_context_missing_new"),
            new(
                "refusal with a new link",
                Settle("""["a11y_absent","freeze_refused","trace_absent"]""", $"dom_artifact_id = '{guard.Dom0:D}', "),
                "incident_context_missing_new"),
        ];
        foreach (var row in refused)
        {
            await AssertRefusedAsync(guard, app: true, row);
            await AssertRefusedAsync(guard, app: false, row);
        }
    }

    /// <summary>One captured incident with no file, in a closed run that holds a file naming another attempt.</summary>
    private async Task<RefusedScenario> SeedRefusedScenarioAsync(int hoursOld)
    {
        var owned = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(owned.Name, 2);
        var incident = await SeedCapturedForRunsAsync(world);
        var attempt = await fixture.ScalarAsync<Guid>(
            world.Database, $"select attempt_id from public.incident where id = '{incident:D}'");
        await AttemptAsync(world, 1, 1, "failed");
        await SeedArtifactAsync(
            world, world.Org, world.Project, world.Plan.Executions[1].ExecutionKey, 1, attempt, "dom_snapshot", "ready");
        await SetIncompleteWindowAsync(world, open: false);
        await AgeIncidentAsync(world, incident, hoursOld);
        return new(owned, world, incident, await IncidentMissingAsync(world, incident));
    }

    private Task<Guid> SeedUnboundTraceAsync(World world) =>
        SeedArtifactAsync(
            world, world.Org, world.Project, world.Plan.Executions[0].ExecutionKey, 1, null, "trace", "ready");

    // The creation time is part of the immutable linkage, so the test lifts that one guard to age the row.
    private Task AgeIncidentAsync(World world, Guid incidentId, int hoursOld) =>
        fixture.ExecuteAsync(
            world.Database,
            "alter table public.incident disable trigger incident_guard; "
            + $"update public.incident set created_at = now() - interval '{hoursOld} hours' where id = '{incidentId:D}'; "
            + "alter table public.incident enable trigger incident_guard");

    private async Task<Guid> InsertLabelAsync(World world, Guid incidentId, string label, Guid? replaces = null)
    {
        var id = Guid.CreateVersion7();
        await using var owner = await OwnerScopeAsync(world);
        if (replaces is { } old)
        {
            (await owner.ExecuteAsync(
                "update public.incident_label set superseded_by = @id where id = @old",
                ("id", id), ("old", old))).ShouldBe(1);
        }

        (await owner.ExecuteAsync(
            "insert into public.incident_label "
            + "(id, org_id, incident_id, label, label_source, rule_id, rule_version, evidence_refs) "
            + "values (@id, @org_id, @incident_id, @label, 'rule', 'fixture_rule', 'tr1', '[]'::jsonb)",
            ("id", id), ("org_id", world.Org), ("incident_id", incidentId), ("label", label))).ShouldBe(1);
        await owner.CommitAsync();
        return id;
    }
}
