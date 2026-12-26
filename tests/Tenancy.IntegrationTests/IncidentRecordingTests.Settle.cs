using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

// The settle after the late window closes: a file that turned ready after the capture is bound and linked, a rejected
// or absent one stays named, and every captured value, the evidence revision and the audit trail stay as they were.
public sealed partial class IncidentRecordingTests
{
    private const string ValidLocatorJson =
        """{"strategy":"css","value":"#save","action":"toBeVisible","match":"none"}""";

    private sealed record SettleScenario(
        DedicatedDatabase Owned, World World, Guid[] Attempts, Guid[] Incidents, Guid Trace0, Guid Dom0, Guid A11y0, Guid Dom3);

    [Fact]
    public async Task Settle_WhileWindowOpen_LeavesEveryIncidentPending_AndLateFileUnbound()
    {
        var scenario = await SeedSettleScenarioAsync();
        await using var owned = scenario.Owned;
        await using var world = scenario.World;
        await SetIncompleteWindowAsync(world, open: true);

        (await SettleRunAsync(world)).ShouldBe(0, "the run's late window is still open");

        foreach (var incident in scenario.Incidents)
        {
            (await IncidentTextAsync(world, incident, "context_state")).ShouldBe("pending");
            (await IncidentTextAsync(world, incident, "context_settled_at")).ShouldBeNull();
        }

        (await ArtifactAttemptAsync(world, scenario.Dom0)).ShouldBeNull("nothing binds a file before the window closes");
        (await ArtifactAttemptAsync(world, scenario.A11y0)).ShouldBeNull();
        (await SettleAuditsAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task Settle_AfterWindowCloses_ClosesEachIncidentByItsFiles()
    {
        var scenario = await SeedSettleScenarioAsync();
        await using var owned = scenario.Owned;
        await using var world = scenario.World;
        await SetIncompleteWindowAsync(world, open: false);

        (await SettleRunAsync(world)).ShouldBe(scenario.Incidents.Length);

        (await IncidentTextAsync(world, scenario.Incidents[0], "context_state")).ShouldBe("complete");
        (await IncidentMissingAsync(world, scenario.Incidents[0])).ShouldBeEmpty();
        (await IncidentTextAsync(world, scenario.Incidents[0], "dom_artifact_id")).ShouldBe(scenario.Dom0.ToString("D"));
        (await IncidentTextAsync(world, scenario.Incidents[0], "a11y_artifact_id")).ShouldBe(scenario.A11y0.ToString("D"));
        (await IncidentTextAsync(world, scenario.Incidents[0], "trace_artifact_id")).ShouldBe(scenario.Trace0.ToString("D"));
        (await ArtifactAttemptAsync(world, scenario.Dom0)).ShouldBe(scenario.Attempts[0].ToString("D"));
        (await ArtifactAttemptAsync(world, scenario.A11y0)).ShouldBe(scenario.Attempts[0].ToString("D"));

        (await IncidentTextAsync(world, scenario.Incidents[1], "context_state")).ShouldBe("partial");
        (await IncidentMissingAsync(world, scenario.Incidents[1])).ShouldBe(["a11y_absent", "dom_rejected"]);
        (await IncidentTextAsync(world, scenario.Incidents[1], "dom_artifact_id")).ShouldBeNull();

        (await IncidentTextAsync(world, scenario.Incidents[2], "context_state")).ShouldBe("partial");
        (await IncidentMissingAsync(world, scenario.Incidents[2])).ShouldBe(["a11y_deleted", "dom_absent"]);
        (await IncidentTextAsync(world, scenario.Incidents[2], "a11y_artifact_id")).ShouldBeNull();

        (await IncidentTextAsync(world, scenario.Incidents[3], "context_state")).ShouldBe("partial");
        (await IncidentMissingAsync(world, scenario.Incidents[3])).ShouldBe(["a11y_absent", "dom_late"]);
        (await IncidentTextAsync(world, scenario.Incidents[3], "dom_artifact_id")).ShouldBeNull();
        (await ArtifactAttemptAsync(world, scenario.Dom3)).ShouldBeNull("a report whose parse has not decided stays unbound");

        foreach (var incident in scenario.Incidents)
        {
            (await IncidentTextAsync(world, incident, "context_settled_at")).ShouldNotBeNull();
        }
    }

    [Fact]
    public async Task Settle_AfterWindowCloses_KeepsCapturedValuesRevisionAndOneAuditPerIncident()
    {
        var scenario = await SeedSettleScenarioAsync();
        await using var owned = scenario.Owned;
        await using var world = scenario.World;
        await SetIncompleteWindowAsync(world, open: false);
        var capturedBefore = new Dictionary<Guid, string>();
        foreach (var incident in scenario.Incidents)
        {
            capturedBefore[incident] = await CapturedColumnsAsync(world, incident);
        }

        var revisionsBefore = await RevisionRowsAsync(world);
        revisionsBefore.ShouldNotBeEmpty("the test needs a revision to prove the settle leaves it untouched");

        (await SettleRunAsync(world)).ShouldBe(scenario.Incidents.Length);

        foreach (var incident in scenario.Incidents)
        {
            (await CapturedColumnsAsync(world, incident)).ShouldBe(capturedBefore[incident]);
            (await IncidentSettleAuditsAsync(world, incident)).ShouldBe(1);
        }

        (await RevisionRowsAsync(world)).ShouldBe(revisionsBefore, "the settle writes no evidence revision");
        (await SettleAuditsAsync(world)).ShouldBe(scenario.Incidents.Length);
        (await SettleRunAsync(world)).ShouldBe(0, "an already settled incident is not settled a second time");
        (await SettleAuditsAsync(world)).ShouldBe(scenario.Incidents.Length);
    }

    private async Task<SettleScenario> SeedSettleScenarioAsync()
    {
        var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 4);
        var recorded = await RecordFailedRunAsync(world, 4);
        var trace0 = await SeedReadyArtifactAsync(world, 0, recorded.Attempts[0], "trace");
        var dom0 = await SeedUploadedArtifactAsync(world, 0, "dom_snapshot");
        var a11y0 = await SeedUploadedArtifactAsync(world, 0, "a11y_snapshot");
        await SeedReadyArtifactAsync(world, 1, recorded.Attempts[1], "trace");
        var dom1 = await SeedUploadedArtifactAsync(world, 1, "dom_snapshot");
        await SeedReadyArtifactAsync(world, 2, recorded.Attempts[2], "trace");
        var a11y2 = await SeedUploadedArtifactAsync(world, 2, "a11y_snapshot");
        await SeedReadyArtifactAsync(world, 3, recorded.Attempts[3], "trace");
        var dom3 = await SeedUploadedArtifactAsync(world, 3, "dom_snapshot");
        foreach (var incident in recorded.Incidents)
        {
            (await CaptureAsync(world, incident)).ShouldBe(1);
        }

        await SetArtifactStateAsync(world, dom0, "ready");
        await SetArtifactStateAsync(world, a11y0, "ready");
        await SetArtifactStateAsync(world, dom1, "rejected");
        await SetArtifactStateAsync(world, a11y2, "ready");
        await SetArtifactStateAsync(world, a11y2, "pending_delete");
        await SetArtifactStateAsync(world, dom3, "ready");
        await InsertQueuedParseTaskAsync(world, dom3);
        return new(dedicated, world, recorded.Attempts, recorded.Incidents, trace0, dom0, a11y0, dom3);
    }

    private sealed record RecordedRun(Guid[] Attempts, Guid[] Incidents);

    private async Task<RecordedRun> RecordFailedRunAsync(World world, int count, bool withLocator = true)
    {
        var attempts = new Guid[count];
        await SeedProducerSlotAsync(world);
        for (var i = 0; i < count; i++)
        {
            attempts[i] = await AttemptAsync(world, i, 1, "failed");
            await InsertFinishedEventAsync(
                world, i, attempts[i], "Error: expect(locator).toBeVisible() failed",
                withLocator ? ValidLocatorJson : null, i + 1);
        }

        await FreezeAsync(world, 1);
        (await RecordAsync(world, 1)).ShouldBe(count);
        var incidents = new Guid[count];
        for (var i = 0; i < count; i++)
        {
            incidents[i] = await IncidentIdOfAttemptAsync(world, attempts[i]);
        }

        return new(attempts, incidents);
    }

    private static async Task<int> SettleRunAsync(World world, int limit = 100)
    {
        await using var caller = await ContractScope.BeginAsync(world.Api, world.Org);
        var settled = await caller.Resolve<SettleRunIncidentsHandler>()
            .Handle(new SettleRunIncidents(world.Project, world.Plan.RunId, limit), Ct);
        await caller.CommitAsync();
        return settled;
    }

    private async Task FireSettleAsync(
        World world,
        IncidentContextSettleLimits? limits = null,
        ILogger<IncidentContextSettleTaskHandler>? logger = null)
    {
        await using var services = world.Api.Services.CreateAsyncScope();
        var handler = new IncidentContextSettleTaskHandler(
            new SweepRoleSource(fixture, world.Database),
            services.ServiceProvider.GetRequiredService<ITenantScopeFactory>(),
            services.ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            limits ?? IncidentContextSettleLimits.Default,
            TimeProvider.System,
            logger ?? NullLogger<IncidentContextSettleTaskHandler>.Instance);
        await handler.HandleAsync(new IncidentContextSettlePayload(), null, Ct);
    }

    private async Task SetIncompleteWindowAsync(World world, bool open, Guid? runId = null)
    {
        var id = runId ?? world.Plan.RunId;
        await RunStateWalk.MoveAsync(fixture, world.Database, id, "incomplete");
        var sql = open
            ? "update public.run set collection_deadline_at = now() + interval '2 hours', late_window_minutes = 1440"
            // Closed as of now: the files seeded so far were requested inside the window.
            : "update public.run set collection_deadline_at = now(), late_window_minutes = 0";
        await fixture.ExecuteAsync(world.Database, sql + $" where id = '{id:D}'");
    }

    private Task<Guid> SeedReadyArtifactAsync(World world, int executionIndex, Guid attemptId, string kind) =>
        SeedArtifactAsync(
            world, world.Org, world.Project, world.Plan.Executions[executionIndex].ExecutionKey, 1, attemptId, kind, "ready");

    private Task<Guid> SeedUploadedArtifactAsync(World world, int executionIndex, string kind) =>
        SeedArtifactAsync(
            world, world.Org, world.Project, world.Plan.Executions[executionIndex].ExecutionKey, 1, null, kind, "uploaded");

    private Task SetArtifactStateAsync(World world, Guid artifactId, string state) =>
        fixture.ExecuteAsync(world.Database, $"update public.artifact set state = '{state}' where id = '{artifactId:D}'");

    private Task<string?> ArtifactAttemptAsync(World world, Guid artifactId) =>
        fixture.ScalarAsync<string?>(
            world.Database, $"select attempt_id::text from public.artifact where id = '{artifactId:D}'");

    private Task<string?> IncidentTextAsync(World world, Guid incidentId, string column) =>
        fixture.ScalarAsync<string?>(
            world.Database, $"select {column}::text from public.incident where id = '{incidentId:D}'");

    private async Task<string[]> IncidentMissingAsync(World world, Guid incidentId)
    {
        var json = await IncidentTextAsync(world, incidentId, "context_missing");
        using var doc = JsonDocument.Parse(json!);
        return [.. doc.RootElement.EnumerateArray().Select(value => value.GetString()!)];
    }

    private Task<string> CapturedColumnsAsync(World world, Guid incidentId) =>
        fixture.ScalarAsync<string>(
            world.Database,
            "select jsonb_build_object('error_text', error_text, 'error_text_truncated', error_text_truncated, "
            + "'error_class', error_class, 'locator_strategy', locator_strategy, 'old_locator', old_locator, "
            + "'old_locator_name', old_locator_name, 'locator_action', locator_action, 'content_hash', content_hash, "
            + "'redaction_report_hash', redaction_report_hash, 'fingerprint', fingerprint, "
            + "'suite_revision_id', suite_revision_id, 'environment_revision_id', environment_revision_id)::text "
            + $"from public.incident where id = '{incidentId:D}'");

    private async Task<string[]> RevisionRowsAsync(World world) =>
        [.. await fixture.ColumnAsync<string>(
            world.Database,
            "select jsonb_build_object('id', id, 'revision_no', revision_no, 'completeness', completeness, "
            + "'missing', missing, 'outcome', outcome, 'artifact_set_hash', artifact_set_hash, "
            + "'event_watermark', event_watermark, 'manifest_hash', manifest_hash, 'created_at', created_at)::text "
            + $"from public.evidence_revision where org_id = '{world.Org:D}' and run_id = '{world.Plan.RunId:D}' "
            + "order by revision_no")];

    private Task<int> SettleAuditsAsync(World world) =>
        CountAsync(world, "audit_log",
            "action = 'incident.context_settled' and actor_type = 'system' and object_type = 'incident' "
            + "and object_id in (select id::text from public.incident)");

    private Task<int> IncidentSettleAuditsAsync(World world, Guid incidentId) =>
        CountAsync(world, "audit_log",
            $"action = 'incident.context_settled' and actor_type = 'system' and object_type = 'incident' "
            + $"and object_id = '{incidentId:D}' and project_id = '{world.Project:D}'");

    private async Task InsertQueuedParseTaskAsync(World world, Guid artifactId)
    {
        await using var scope = await TenantScope.BeginAsync(fixture.AppConnectionString(world.Database), world.Org);
        var taskId = Guid.CreateVersion7();
        (await scope.ExecuteAsync(
            "insert into public.task (id, org_id, queue, task_type, payload, idempotency_key, state) "
            + "values (@id, @org_id, 'default', 'artifact_parse', "
            + "jsonb_build_object('artifact_id', @artifact_id::text), @idempotency_key, 'queued')",
            ("id", taskId), ("org_id", world.Org),
            ("artifact_id", artifactId.ToString("D", CultureInfo.InvariantCulture)),
            ("idempotency_key", "outbox:" + taskId.ToString("D", CultureInfo.InvariantCulture)))).ShouldBe(1);
        await scope.CommitAsync();
    }
}
