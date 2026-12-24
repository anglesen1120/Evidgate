using System.Text.Json;
using Evidgate.Modules.Healing.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

// The worker half of the incident context capture: a real freeze, the record_incidents task, its outbox event and the
// incident.created task capture the failing attempt's context end to end, in their own tenant transactions.
public sealed partial class ReconcileRunTests
{
    private const string Captured = "incident.context_captured";

    [Fact]
    public async Task Incident_Created_Task_Captures_Masked_Context_Locator_And_Trace_Link()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartIncidentWorldAsync(owned.Name);
        await FreezeWithFailedAttemptAsync(world);
        var execution = world.Plan.Executions[0];
        var attemptId = await _fixture.ScalarAsync<Guid>(
            world.Database,
            $"select id from public.case_attempt where org_id = '{world.Org:D}' and run_id = '{world.RunId:D}' "
            + $"and execution_key = '{execution.ExecutionKey}' and attempt_no = 2");
        var email = "capture.person" + "@" + "example.test";
        var errorSummary = $"Error: expect(locator).toBeVisible() failed\ntext with {email} and more";
        var payload = JsonSerializer.Serialize(new
        {
            ext = new
            {
                error_summary = errorSummary,
                failed_locator = new { strategy = "role", value = "button", name = "Save", action = "toBeVisible", match = "none" },
            },
        });
        var traceId = Guid.CreateVersion7();
        var traceHash = "sha256:" + new string('c', 64);
        await using (var seed = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database)))
        {
            (await seed.ExecuteAsync(
                """
                insert into public.event
                  (id, org_id, run_id, event_id, producer_id, sequence, execution_key, attempt_no, type,
                   normalized_status, payload_hash, payload)
                values (@id, @org_id, @run_id, @event_id, 'shard-1', 10, @execution_key, 2,
                        'test.finished', 'failed', @payload_hash, @payload::jsonb)
                """,
                ("id", Guid.CreateVersion7()), ("org_id", world.Org), ("run_id", world.RunId),
                ("event_id", Guid.CreateVersion7()), ("execution_key", execution.ExecutionKey),
                ("payload_hash", "sha256:" + new string('e', 64)), ("payload", payload))).ShouldBe(1);
            (await seed.ExecuteAsync(
                """
                insert into public.artifact
                  (id, org_id, project_id, run_id, execution_key, attempt_no, attempt_id, kind, object_key,
                   media_type, checksum, sensitivity, scan_state, state)
                values (@id, @org_id, @project_id, @run_id, @execution_key, 2, @attempt_id, 'trace',
                        'pending/' || @org_id::text || '/' || @id::text, 'application/zip', @checksum,
                        'normal', 'clean', 'ready')
                """,
                ("id", traceId), ("org_id", world.Org), ("project_id", world.Project), ("run_id", world.RunId),
                ("execution_key", execution.ExecutionKey), ("attempt_id", attemptId),
                ("checksum", traceHash))).ShouldBe(1);
            await seed.CommitAsync();
        }

        await DispatchOutboxAsync(world);
        await PollAsync(world, HealingDelivery);
        await PollAsync(world, RecordIncidents);
        var incidentId = await world.ScalarAsync<Guid>(
            $"select id from public.incident where org_id = '{world.Org:D}' and attempt_id = '{attemptId:D}'");
        await DispatchOutboxAsync(world);
        await PollAsync(world, "default");

        (await TasksAsync(world, IncidentCreated.Action, "state = 'done' and attempts = 1")).ShouldBe(1);
        var row = JsonDocument.Parse(await world.ScalarAsync<string>(
            $"select jsonb_build_object('error_text', error_text, 'truncated', error_text_truncated, "
            + "'error_class', error_class, 'strategy', locator_strategy, 'value', old_locator, "
            + "'name', old_locator_name, 'action', locator_action, 'dom', dom_artifact_id, "
            + "'a11y', a11y_artifact_id, 'trace', trace_artifact_id, 'hash', content_hash, "
            + "'report', redaction_report_hash, 'missing', context_missing, 'state', context_state, "
            + "'suite', suite_revision_id, 'environment', environment_revision_id)::text "
            + $"from public.incident where id = '{incidentId:D}'")).RootElement;

        var text = row.GetProperty("error_text").GetString();
        text.ShouldNotBeNull();
        text.ShouldNotContain(email, Case.Sensitive);
        text.ShouldContain("[redacted:email]", Case.Sensitive);
        row.GetProperty("truncated").GetBoolean().ShouldBeFalse();
        row.GetProperty("error_class").GetString().ShouldBe("locator_not_found");
        row.GetProperty("strategy").GetString().ShouldBe("role");
        row.GetProperty("value").GetString().ShouldBe("button");
        row.GetProperty("name").GetString().ShouldBe("Save");
        row.GetProperty("action").GetString().ShouldBe("toBeVisible");
        row.GetProperty("trace").GetGuid().ShouldBe(traceId);
        row.GetProperty("dom").ValueKind.ShouldBe(JsonValueKind.Null);
        row.GetProperty("a11y").ValueKind.ShouldBe(JsonValueKind.Null);
        row.GetProperty("hash").GetString()!.ShouldMatch("^sha256:[0-9a-f]{64}$");
        row.GetProperty("report").GetString()!.ShouldMatch("^sha256:[0-9a-f]{64}$");
        row.GetProperty("missing").EnumerateArray().Select(v => v.GetString()).Order()
            .ShouldBe(["a11y_absent", "dom_absent"]);
        row.GetProperty("state").GetString().ShouldBe("pending");
        row.GetProperty("suite").GetGuid().ShouldBe(await world.ScalarAsync<Guid>(
            $"select suite_revision_id from public.run where org_id = '{world.Org:D}' and id = '{world.RunId:D}'"));
        row.GetProperty("environment").GetGuid().ShouldBe(await world.ScalarAsync<Guid>(
            $"select environment_revision_id from public.run where org_id = '{world.Org:D}' and id = '{world.RunId:D}'"));
        var audit = $"org_id = '{world.Org:D}' and action = '{Captured}' and object_type = 'incident' "
            + $"and object_id = '{incidentId:D}' and actor_type = 'system'";
        (await world.CountAsync("audit_log", audit)).ShouldBe(1);

        // A replayed task finds the hash set: nothing is rewritten and no second audit row appears.
        var hashBefore = row.GetProperty("hash").GetString();
        await _fixture.ExecuteAsync(
            world.Database,
            $"update public.task set state = 'queued', attempts = 0 where task_type = '{IncidentCreated.Action}'");
        await PollAsync(world, "default");
        (await world.ScalarAsync<string>($"select content_hash from public.incident where id = '{incidentId:D}'"))
            .ShouldBe(hashBefore);
        (await world.CountAsync("audit_log", audit)).ShouldBe(1);
    }
}
