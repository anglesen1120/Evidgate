using System.Text.Json;
using Evidgate.Modules.Healing.Application;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

// Locator absence/drop codes and the file-selection matrix of the context capture, on real PostgreSQL.
public sealed partial class IncidentRecordingTests
{
    [Fact]
    public async Task Capture_Locator_Absent_Marker_And_Tampered_Store_Drop_Codes()
    {
        await using var world = await StartAsync(3);
        var attempts = new[]
        {
            await AttemptAsync(world, 0, 1, "failed"),
            await AttemptAsync(world, 1, 1, "failed"),
            await AttemptAsync(world, 2, 1, "failed"),
        };
        await SeedProducerSlotAsync(world);
        await InsertFinishedEventAsync(world, 0, attempts[0], "Error: something failed", null, 1);
        await InsertFinishedEventAsync(world, 1, attempts[1], "Error: something failed", """{"rejected":true}""", 2);
        await InsertFinishedEventAsync(
            world, 2, attempts[2], "Error: something failed", """{"strategy":"css","value":"#save","extra":"tampered"}""", 3);
        await FreezeAsync(world, 1);
        (await RecordAsync(world, 1)).ShouldBe(3);

        var expected = new[] { "locator_absent", "locator_dropped", "locator_dropped" };
        for (var i = 0; i < attempts.Length; i++)
        {
            var incidentId = await IncidentIdOfAttemptAsync(world, attempts[i]);
            (await CaptureAsync(world, incidentId)).ShouldBe(1);
            using var doc = JsonDocument.Parse(await IncidentJsonAsync(world, incidentId));
            var row = doc.RootElement;
            row.GetProperty("locator_strategy").ValueKind.ShouldBe(JsonValueKind.Null, $"case {i}");
            row.GetProperty("old_locator").ValueKind.ShouldBe(JsonValueKind.Null, $"case {i}");
            row.GetProperty("old_locator_name").ValueKind.ShouldBe(JsonValueKind.Null, $"case {i}");
            row.GetProperty("locator_action").ValueKind.ShouldBe(JsonValueKind.Null, $"case {i}");
            Missing(row).ShouldContain(expected[i], $"case {i}");
            row.GetProperty("error_class").GetString().ShouldBe("other");
        }
    }

    [Fact]
    public async Task Capture_Reads_The_Live_Report_When_A_Raw_Report_Event_Arrives_After_It()
    {
        await using var world = await StartAsync(1);
        var attempt = await AttemptAsync(world, 0, 1, "failed");
        await SeedProducerSlotAsync(world);
        await InsertFinishedEventAsync(
            world, 0, attempt, "Error: the save button is gone",
            """{"strategy":"role","value":"button","name":"Save","action":"toBeVisible","match":"none"}""", 1);
        await InsertFinishedEventAsync(world, 0, attempt, string.Empty, null, 2, rawReport: true);
        await FreezeAsync(world, 1);
        (await RecordAsync(world, 1)).ShouldBe(1);

        var incidentId = await IncidentIdOfAttemptAsync(world, attempt);
        (await CaptureAsync(world, incidentId)).ShouldBe(1);
        using var doc = JsonDocument.Parse(await IncidentJsonAsync(world, incidentId));
        var row = doc.RootElement;

        row.GetProperty("error_text").GetString().ShouldBe("Error: the save button is gone");
        row.GetProperty("locator_strategy").GetString().ShouldBe("role");
        row.GetProperty("old_locator").GetString().ShouldBe("button");
        row.GetProperty("old_locator_name").GetString().ShouldBe("Save");
        Missing(row).ShouldNotContain("locator_absent");
    }

    [Fact]
    public async Task Capture_File_Selection_Links_One_Bound_Ready_Artifact_And_Codes_Each_Miss()
    {
        await using var world = await StartAsync(6);
        var attempts = new Guid[6];
        for (var i = 0; i < attempts.Length; i++)
        {
            attempts[i] = await AttemptAsync(world, i, 1, "failed");
        }

        await SeedProducerSlotAsync(world);
        for (var i = 0; i < attempts.Length; i++)
        {
            await InsertFinishedEventAsync(world, i, attempts[i], "Error: something failed", null, i + 1);
        }

        var user = Guid.CreateVersion7();
        var foreignOrg = await CreateOrgAsync(world.Client, user, Unique.Slug("ctx-foreign"));
        var foreignProject = await CreateProjectAsync(world.Client, user, foreignOrg, "ctx-foreign-project");
        var foreignPlan = await EvaluationPlanSeeder.SeedAsync(fixture, world.Database, foreignOrg, 1);
        var executions = world.Plan.Executions;

        var linked = await SeedArtifactAsync(
            world, world.Org, world.Project, executions[0].ExecutionKey, 1, attempts[0], "trace", "ready");
        await SeedArtifactAsync(
            world, world.Org, world.Project, executions[1].ExecutionKey, 1, attempts[1], "trace", "uploaded");
        await SeedArtifactAsync(
            world, world.Org, world.Project, executions[2].ExecutionKey, 1, attempts[2], "trace", "rejected");
        await SeedArtifactAsync(
            world, world.Org, world.Project, executions[3].ExecutionKey, 2, null, "trace", "ready");
        await SeedArtifactAsync(
            world, world.Org, world.Project, executions[4].ExecutionKey, 1, null, "trace", "ready");
        await SeedArtifactAsync(
            world, foreignOrg, foreignProject, foreignPlan.Executions[0].ExecutionKey, 1, null, "trace", "ready",
            foreignPlan.RunId);

        await FreezeAsync(world, 1);
        (await RecordAsync(world, 1)).ShouldBe(6);

        var expected = new[]
        {
            (string?)null, "trace_pending", "trace_rejected", "trace_other_attempt", "trace_late", "trace_absent",
        };
        for (var i = 0; i < attempts.Length; i++)
        {
            var incidentId = await IncidentIdOfAttemptAsync(world, attempts[i]);
            (await CaptureAsync(world, incidentId)).ShouldBe(1);
            using var doc = JsonDocument.Parse(await IncidentJsonAsync(world, incidentId));
            var row = doc.RootElement;
            var missing = Missing(row);
            if (expected[i] is null)
            {
                row.GetProperty("trace_artifact_id").GetGuid().ShouldBe(linked);
                missing.ShouldNotContain("trace_absent");
                missing.ShouldNotContain("trace_pending");
                missing.ShouldNotContain("trace_late");
            }
            else
            {
                row.GetProperty("trace_artifact_id").ValueKind.ShouldBe(JsonValueKind.Null, $"case {i}");
                missing.ShouldContain(expected[i]!, $"case {i}");
            }

            missing.ShouldContain("dom_absent");
            missing.ShouldContain("a11y_absent");
        }
    }

    private async Task SeedProducerSlotAsync(World world)
    {
        await using var owner = await OwnerScopeAsync(world);
        await owner.ExecuteAsync(
            """
            insert into public.producer_slot (id, org_id, run_id, shard_index, producer_id)
            values (@id, @org_id, @run_id, 1, 'shard-1')
            on conflict do nothing
            """,
            ("id", Guid.CreateVersion7()), ("org_id", world.Org), ("run_id", world.Plan.RunId));
        await owner.CommitAsync();
    }

    private async Task InsertFinishedEventAsync(
        World world, int executionIndex, Guid attemptId, string errorSummary, string? failedLocatorJson, long sequence,
        bool rawReport = false)
    {
        var execution = world.Plan.Executions[executionIndex];
        var attemptNo = await fixture.ScalarAsync<int>(
            world.Database, $"select attempt_no from public.case_attempt where id = '{attemptId:D}'");
        var ext = new Dictionary<string, object?> { ["schema"] = "playwright/1" };
        if (errorSummary.Length > 0)
        {
            ext["error_summary"] = errorSummary;
        }

        if (failedLocatorJson is not null)
        {
            using var member = JsonDocument.Parse(failedLocatorJson);
            ext["failed_locator"] = member.RootElement.Clone();
        }

        // Live ingestion stores the ext members themselves as the payload; a raw report wraps them.
        var payload = rawReport
            ? JsonSerializer.Serialize(new Dictionary<string, object?> { ["ext"] = ext })
            : JsonSerializer.Serialize(ext);
        await using var owner = await OwnerScopeAsync(world);
        (await owner.ExecuteAsync(
            """
            insert into public.event
              (id, org_id, run_id, event_id, producer_id, sequence, execution_key, attempt_no, type,
               normalized_status, payload_hash, payload)
            values (@id, @org_id, @run_id, @event_id, 'shard-1', @sequence, @execution_key, @attempt_no,
                    'test.finished', 'failed', @payload_hash, @payload::jsonb)
            """,
            ("id", Guid.CreateVersion7()), ("org_id", world.Org), ("run_id", world.Plan.RunId),
            ("event_id", Guid.CreateVersion7()), ("sequence", sequence),
            ("execution_key", execution.ExecutionKey), ("attempt_no", attemptNo),
            ("payload_hash", "sha256:" + new string('e', 64)), ("payload", payload))).ShouldBe(1);
        await owner.CommitAsync();
    }

    private async Task<Guid> SeedArtifactAsync(
        World world,
        Guid org,
        Guid project,
        string executionKey,
        int attemptNo,
        Guid? attemptId,
        string kind,
        string state,
        Guid? runId = null)
    {
        var id = Guid.CreateVersion7();
        var checksum = "sha256:" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        await using var owner = await OwnerScopeAsync(world);
        (await owner.ExecuteAsync(
            """
            insert into public.artifact
              (id, org_id, project_id, run_id, execution_key, attempt_no, attempt_id, kind, object_key,
               media_type, checksum, sensitivity, scan_state, state)
            values (@id, @org_id, @project_id, @run_id, @execution_key, @attempt_no, @attempt_id, @kind,
                    'pending/' || @org_id::text || '/' || @id::text, 'application/octet-stream', @checksum,
                    'normal', 'clean', @state)
            """,
            ("id", id), ("org_id", org), ("project_id", project), ("run_id", runId ?? world.Plan.RunId),
            ("execution_key", executionKey), ("attempt_no", attemptNo),
            ("attempt_id", (object?)attemptId ?? DBNull.Value), ("kind", kind),
            ("checksum", checksum), ("state", state))).ShouldBe(1);
        await owner.CommitAsync();
        return id;
    }

    private Task<TenantScope> OwnerScopeAsync(World world) =>
        TenantScope.BeginAsync(fixture.OwnerConnectionString(world.Database));

    private Task<Guid> IncidentIdOfAttemptAsync(World world, Guid attemptId) =>
        fixture.ScalarAsync<Guid>(
            world.Database, $"select id from public.incident where org_id = '{world.Org:D}' and attempt_id = '{attemptId:D}'");

    private static async Task<int> CaptureAsync(World world, Guid incidentId)
    {
        await using var caller = await ContractScope.BeginAsync(world.Api, world.Org);
        var result = await caller.Resolve<CaptureIncidentContextHandler>()
            .Handle(new CaptureIncidentContext(world.Project, world.Plan.RunId, incidentId), Ct);
        result.IsSuccess.ShouldBeTrue();
        await caller.CommitAsync();
        return result.Value;
    }

    private Task<string> IncidentJsonAsync(World world, Guid incidentId) =>
        fixture.ScalarAsync<string>(
            world.Database,
            "select jsonb_build_object('error_text', error_text, 'error_class', error_class, "
            + "'locator_strategy', locator_strategy, 'old_locator', old_locator, 'old_locator_name', old_locator_name, "
            + "'locator_action', locator_action, 'dom_artifact_id', dom_artifact_id, 'a11y_artifact_id', a11y_artifact_id, "
            + "'trace_artifact_id', trace_artifact_id, 'content_hash', content_hash, "
            + "'redaction_report_hash', redaction_report_hash, 'context_missing', context_missing, "
            + "'context_state', context_state)::text "
            + $"from public.incident where id = '{incidentId:D}'");

    private static string[] Missing(JsonElement row) =>
        [.. row.GetProperty("context_missing").EnumerateArray().Select(value => value.GetString()!)];
}
