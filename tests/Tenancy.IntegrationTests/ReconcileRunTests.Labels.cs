using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

// The worker half of the rule first-label path: a real freeze reaches the capture, the capture enqueues one
// evaluate_incident_rules task, and that task writes one immutable label and moves the incident to triaged.
public sealed partial class ReconcileRunTests
{
    private const string ClickError = "Error: locator.click: Timeout 30000ms exceeded.";
    private const string ClickLocator = """{"strategy":"css","value":"#save","action":"click","match":"none"}""";

    [Fact]
    public async Task freeze_to_rule_label()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await ArrangeFourFailuresAsync(owned.Name);
        (int Index, string Label, string Rule)[] expected =
        [
            (0, IncidentLabels.TestDrift, "locator_missing_on_action"),
            (1, IncidentLabels.Unknown, "locator_missing_on_assertion"),
            (2, IncidentLabels.ProductDefect, "assertion_mismatch"),
            (3, IncidentLabels.Environment, "navigation"),
        ];
        foreach (var (index, label, rule) in expected)
        {
            var incident = await IncidentOfExecutionAsync(world, index, attemptNo: 2);
            await AssertRuleLabelAsync(world, incident, label, rule);
        }

        (await TasksAsync(world, EvaluateRules, "state = 'done' and attempts = 1")).ShouldBe(4);
        await AssertLabelsOverHttpAsync(world, expected);
    }

    // The same four labels as the list and the detail answer them; another organization sees none of them.
    private async Task AssertLabelsOverHttpAsync(IngestTestWorld world, (int Index, string Label, string Rule)[] expected)
    {
        await using var api = TenancyApiFactory.GrantAll(_fixture.AppConnectionString(world.Database));
        using var client = api.CreateClient();
        var caller = TenancyApiFactory.Caller(world.Org, Guid.CreateVersion7());
        api.Statements.Clear();
        var page = await client.SendAsync(HttpMethod.Get, $"/v1/projects/{world.Project}/incidents", caller);
        page.Status.ShouldBe(HttpStatusCode.OK);
        api.Statements.Snapshot().Count(sql => sql.Contains("public.incident", StringComparison.Ordinal)).ShouldBe(1);
        var items = page.Body.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("id").GetGuid());
        items.Count.ShouldBe(expected.Length);
        foreach (var (index, label, rule) in expected)
        {
            var incident = await IncidentOfExecutionAsync(world, index, attemptNo: 2);
            var detail = await client.SendAsync(HttpMethod.Get, $"/v1/incidents/{incident}", caller);
            detail.Status.ShouldBe(HttpStatusCode.OK);
            foreach (var body in new[] { items[incident], detail.Body })
            {
                body.GetProperty("state").GetString().ShouldBe("triaged");
                var given = body.GetProperty("label");
                given.EnumerateObject().Select(member => member.Name).Order(StringComparer.Ordinal)
                    .ShouldBe(["created_at", "rule_id", "source", "value"]);
                given.GetProperty("value").GetString().ShouldBe(label);
                given.GetProperty("source").GetString().ShouldBe(IncidentLabelSources.Rule);
                given.GetProperty("rule_id").GetString().ShouldBe(rule);
                given.GetProperty("created_at").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.UnixEpoch);
            }
        }

        var (otherOrg, _) = await world.CreateOtherOrgAsync(Unique.Slug("label-reader"));
        var outsider = TenancyApiFactory.Caller(otherOrg, Guid.CreateVersion7());
        var foreignDetail = await client.SendAsync(HttpMethod.Get, $"/v1/incidents/{items.Keys.First()}", outsider);
        foreignDetail.Status.ShouldBe(HttpStatusCode.NotFound);
        var foreignList = await client.SendAsync(HttpMethod.Get, $"/v1/projects/{world.Project}/incidents", outsider);
        (foreignList.Status == HttpStatusCode.NotFound || foreignList.Body.GetProperty("items").GetArrayLength() == 0)
            .ShouldBeTrue();
    }

    [Fact]
    public async Task redelivery_writes_once()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartRuleWorldAsync(owned.Name);
        await SeedRuleFailureAsync(world, 0, 10, ClickError, ClickLocator);
        await StartIncompleteRunAsync(world);
        await DriveToCaptureAsync(world, 1);
        var incident = await IncidentOfExecutionAsync(world, 0, attemptNo: 2);
        var task = $"task_type = '{EvaluateRules}' and idempotency_key = '{IncidentTasks.RulesKey(world.Org, incident)}'";

        await AssertRolledBackAttemptWritesNothingAsync(world, incident);
        var version = $"select version from public.incident where id = '{incident:D}'";
        var captured = await world.ScalarAsync<int>(version);

        await PollAsync(world, EvaluateRules);
        await AssertRuleLabelAsync(world, incident, IncidentLabels.TestDrift, "locator_missing_on_action");
        var labelled = captured + 1;
        (await world.ScalarAsync<int>(version)).ShouldBe(labelled);

        await _fixture.ExecuteAsync(
            world.Database,
            $"update public.task set state = 'queued', attempts = 0, available_at = now() where {task}");
        await PollAsync(world, EvaluateRules);

        var writer = world.Host.Services.GetRequiredService<ITaskQueueWriter>();
        (await writer.EnqueueAsync(
            new TaskEnqueue
            {
                Queue = EvaluateRules,
                TaskType = EvaluateRules,
                PayloadJson = IncidentTasks.ToJson(
                    new EvaluateIncidentRulesPayload(world.Org, world.Project, world.RunId, incident)),
                IdempotencyKey = IncidentTasks.RulesKey(world.Org, incident) + ":again",
                OrgId = world.Org,
            },
            Token)).ShouldNotBeNull();
        await _fixture.ExecuteAsync(
            world.Database,
            $"update public.task set state = 'queued', attempts = 0, available_at = now() where {task}");
        var consumer = world.Host.Services.GetRequiredService<TaskConsumer>();
        var processed = await Task.WhenAll(
            consumer.PollOnceAsync(EvaluateRules, Token), consumer.PollOnceAsync(EvaluateRules, Token));
        processed.Sum().ShouldBe(2);
        (await TasksAsync(world, EvaluateRules, $"payload->>'incident_id' = '{incident:D}' and state = 'done'")).ShouldBe(2);
        await AssertRuleLabelAsync(world, incident, IncidentLabels.TestDrift, "locator_missing_on_action");
        (await world.ScalarAsync<int>(version)).ShouldBe(labelled);
    }

    [Fact]
    public async Task closed_incident_keeps_state_but_stores_label()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartRuleWorldAsync(owned.Name);
        await SeedRuleFailureAsync(world, 0, 10, ClickError, ClickLocator);
        await StartIncompleteRunAsync(world);
        await DriveToCaptureAsync(world, 1);
        var incident = await IncidentOfExecutionAsync(world, 0, attemptNo: 2);
        await _fixture.ExecuteAsync(
            world.Database, $"update public.incident set state = 'triaged' where id = '{incident:D}'");
        await _fixture.ExecuteAsync(
            world.Database, $"update public.incident set state = 'closed' where id = '{incident:D}'");
        var before = await world.ScalarAsync<int>($"select version from public.incident where id = '{incident:D}'");

        await PollAsync(world, EvaluateRules);

        (await world.ScalarAsync<string>($"select state from public.incident where id = '{incident:D}'")).ShouldBe("closed");
        (await world.ScalarAsync<int>($"select version from public.incident where id = '{incident:D}'")).ShouldBe(before);
        (await world.CountAsync(
            "incident_label",
            $"incident_id = '{incident:D}' and label = '{IncidentLabels.TestDrift}' and label_source = 'rule' "
            + "and superseded_by is null")).ShouldBe(1);
        var metadata = JsonDocument.Parse(await world.ScalarAsync<string>(
            $"select metadata::text from public.audit_log where org_id = '{world.Org:D}' and action = 'incident.labeled' "
            + $"and object_id = '{incident:D}'")).RootElement;
        metadata.GetProperty("rule_id").GetString().ShouldBe("tr1/locator_missing_on_action");
        metadata.GetProperty("outcome").GetString().ShouldBe(IncidentLabels.TestDrift);
        metadata.TryGetProperty("from_state", out _).ShouldBeFalse();
        metadata.TryGetProperty("to_state", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task foreign_payload_writes_nothing()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartRuleWorldAsync(owned.Name);
        await SeedRuleFailureAsync(world, 0, 10, ClickError, ClickLocator);
        await StartIncompleteRunAsync(world);
        await DriveToCaptureAsync(world, 1);
        var incident = await IncidentOfExecutionAsync(world, 0, attemptNo: 2);
        var task = $"task_type = '{EvaluateRules}' and idempotency_key = '{IncidentTasks.RulesKey(world.Org, incident)}'";

        await _fixture.ExecuteAsync(
            world.Database,
            $"update public.task set payload = "
            + $"jsonb_set(payload, '{{incident_id}}', to_jsonb('{Guid.CreateVersion7():D}'::uuid)) where {task}");
        await PollAsync(world, EvaluateRules);
        (await TasksAsync(world, EvaluateRules, "state = 'done' and attempts = 1")).ShouldBe(1);
        await AssertNothingWrittenAsync(world, incident);

        // The right incident under another run of the same organization is not this task's incident either.
        await _fixture.ExecuteAsync(
            world.Database,
            "update public.task set state = 'queued', attempts = 0, available_at = now(), "
            + $"payload = jsonb_set(jsonb_set(payload, '{{incident_id}}', to_jsonb('{incident:D}'::uuid)), "
            + $"'{{run_id}}', to_jsonb('{Guid.CreateVersion7():D}'::uuid)) where {task}");
        await PollAsync(world, EvaluateRules);
        (await TasksAsync(world, EvaluateRules, "state = 'done' and attempts = 1")).ShouldBe(1);
        await AssertNothingWrittenAsync(world, incident);

        var (otherOrg, _) = await world.CreateOtherOrgAsync(Unique.Slug("label-other"));
        await _fixture.ExecuteAsync(
            world.Database,
            "update public.task set state = 'queued', attempts = 0, max_attempts = 1, "
            + $"payload = jsonb_set(payload, '{{org_id}}', to_jsonb('{otherOrg:D}'::uuid)) where {task}");
        await PollAsync(world, EvaluateRules);
        (await TasksAsync(world, EvaluateRules, "state = 'dead_letter' and attempts = 1")).ShouldBe(1);
        await AssertNothingWrittenAsync(world, incident);

        await _fixture.ExecuteAsync(
            world.Database,
            "update public.task set state = 'queued', attempts = 0, max_attempts = 3, available_at = now(), "
            + $"payload = jsonb_build_object('org_id', '{world.Org:D}'::uuid, 'project_id', '{world.Project:D}'::uuid, "
            + $"'run_id', '{world.RunId:D}'::uuid, 'incident_id', '{incident:D}'::uuid)::jsonb where {task}");
        await PollAsync(world, EvaluateRules);
        await AssertRuleLabelAsync(world, incident, IncidentLabels.TestDrift, "locator_missing_on_action");
    }

    private Task<IngestTestWorld> StartRuleWorldAsync(string database, int executions = 1) =>
        StartWithQueueAsync(
            attemptsSkip: executions,
            database: database,
            planned: executions,
            configure: services => services.PostConfigure<TasksOptions>(options =>
            {
                foreach (var type in new[] { PolicyDelivery, HealingDelivery, RecordIncidents, EvaluateRules })
                {
                    options.QueueRoutes.Add(new QueueRouteOptions { TaskType = type, Queue = type });
                }
            }));

    private async Task<IngestTestWorld> ArrangeFourFailuresAsync(string database)
    {
        var world = await StartRuleWorldAsync(database, executions: 4);
        await SeedRuleFailureAsync(world, 0, 10, ClickError, ClickLocator);
        await SeedRuleFailureAsync(
            world, 1, 11, "Error: expect(locator).toBeVisible() failed",
            """{"strategy":"role","value":"button","name":"Save draft","action":"toBeVisible","match":"none"}""");
        await SeedRuleFailureAsync(
            world, 2, 12, "Error: expect(locator).toHaveText() failed",
            """{"strategy":"css","value":"#total","action":"toHaveText","match":"one"}""");
        await SeedRuleFailureAsync(
            world, 3, 13, "Error: page.goto: net::ERR_CONNECTION_REFUSED at https://app.example.test/", null);
        await StartIncompleteRunAsync(world);
        await DriveToCaptureAsync(world, 4);
        await DrainQueueAsync(world, EvaluateRules, 4);
        return world;
    }

    private async Task<Guid> SeedRuleFailureAsync(
        IngestTestWorld world, int executionIndex, long sequence, string errorSummary, string? failedLocatorJson,
        bool rawReportShape = false)
    {
        var execution = world.Plan.Executions[executionIndex];
        var attemptId = Guid.CreateVersion7();
        var ext = new Dictionary<string, object?> { ["schema"] = "playwright/1", ["error_summary"] = errorSummary };
        if (failedLocatorJson is not null)
        {
            using var member = JsonDocument.Parse(failedLocatorJson);
            ext["failed_locator"] = member.RootElement.Clone();
        }

        // Live ingestion stores the ext members themselves; the raw-report writers wrap them in "ext".
        var payload = rawReportShape
            ? JsonSerializer.Serialize(new Dictionary<string, object?> { ["ext"] = ext })
            : JsonSerializer.Serialize(ext);
        await using var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database));
        (await owner.ExecuteAsync(
            """
            insert into public.case_attempt
              (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            values (@id, @org_id, @run_id, @execution_key, @case_id, 2, 'failed', 'failed')
            """,
            ("id", attemptId), ("org_id", world.Org), ("run_id", world.RunId),
            ("execution_key", execution.ExecutionKey), ("case_id", execution.CaseId))).ShouldBe(1);
        (await owner.ExecuteAsync(
            """
            insert into public.event
              (id, org_id, run_id, event_id, producer_id, sequence, execution_key, attempt_no, type,
               normalized_status, payload_hash, payload)
            values (@id, @org_id, @run_id, @event_id, 'shard-1', @sequence, @execution_key, 2,
                    'test.finished', 'failed', @payload_hash, @payload::jsonb)
            """,
            ("id", Guid.CreateVersion7()), ("org_id", world.Org), ("run_id", world.RunId),
            ("event_id", Guid.CreateVersion7()), ("sequence", sequence),
            ("execution_key", execution.ExecutionKey),
            ("payload_hash", "sha256:" + new string('e', 64)), ("payload", payload))).ShouldBe(1);
        await owner.CommitAsync();
        return attemptId;
    }

    private static Task<Guid> IncidentOfExecutionAsync(IngestTestWorld world, int executionIndex, int attemptNo) =>
        world.ScalarAsync<Guid>(
            $"select i.id from public.incident i join public.case_attempt a on a.id = i.attempt_id "
            + $"where i.org_id = '{world.Org:D}' "
            + $"and a.execution_key = '{world.Plan.Executions[executionIndex].ExecutionKey}' "
            + $"and a.attempt_no = {attemptNo}");

    private static async Task DriveToCaptureAsync(IngestTestWorld world, int incidents)
    {
        await DispatchOutboxAsync(world);
        await PollAsync(world, HealingDelivery);
        await PollAsync(world, RecordIncidents);
        (await IncidentsAsync(world)).ShouldBe(incidents);
        await DispatchOutboxAsync(world);
        await DrainQueueAsync(world, "default", incidents);
    }

    private static async Task DrainQueueAsync(IngestTestWorld world, string queue, int expected)
    {
        var processed = await world.Host.Services.GetRequiredService<TaskConsumer>().PollOnceAsync(queue, Token);
        processed.ShouldBe(expected);
    }

    private static async Task AssertNothingWrittenAsync(IngestTestWorld world, Guid incident)
    {
        (await world.CountAsync("incident_label", $"incident_id = '{incident:D}'")).ShouldBe(0);
        (await world.CountAsync("audit_log", $"action = 'incident.labeled' and object_id = '{incident:D}'")).ShouldBe(0);
        (await world.ScalarAsync<string>($"select state from public.incident where id = '{incident:D}'")).ShouldBe("open");
    }

    private static async Task AssertRuleLabelAsync(
        IngestTestWorld world, Guid incident, string label, string ruleId)
    {
        (await world.ScalarAsync<string>($"select state from public.incident where id = '{incident:D}'")).ShouldBe("triaged");
        var labels = await world.ScalarAsync<string>(
            $"select coalesce(jsonb_agg(jsonb_build_object('label', label, 'source', label_source, 'rule', rule_id, "
            + "'version', rule_version, 'reason', reason, 'created_by', created_by, 'current', superseded_by is null)), "
            + $"'[]'::jsonb)::text from public.incident_label where org_id = '{world.Org:D}' "
            + $"and incident_id = '{incident:D}'");
        using var labelDoc = JsonDocument.Parse(labels);
        var rows = labelDoc.RootElement.EnumerateArray().ToList();
        rows.Count.ShouldBe(1);
        rows[0].GetProperty("label").GetString().ShouldBe(label);
        rows[0].GetProperty("source").GetString().ShouldBe(IncidentLabelSources.Rule);
        rows[0].GetProperty("rule").GetString().ShouldBe(ruleId);
        rows[0].GetProperty("version").GetString().ShouldBe(IncidentTriageRules.Version);
        rows[0].GetProperty("reason").ValueKind.ShouldBe(JsonValueKind.Null);
        rows[0].GetProperty("created_by").ValueKind.ShouldBe(JsonValueKind.Null);
        rows[0].GetProperty("current").GetBoolean().ShouldBeTrue();

        var audits = await world.ScalarAsync<string>(
            $"select coalesce(jsonb_agg(metadata), '[]'::jsonb)::text from public.audit_log "
            + $"where org_id = '{world.Org:D}' and action = 'incident.labeled' and object_type = 'incident' "
            + $"and object_id = '{incident:D}'");
        using var auditDoc = JsonDocument.Parse(audits);
        var entries = auditDoc.RootElement.EnumerateArray().ToList();
        entries.Count.ShouldBe(1);
        entries[0].GetProperty("rule_id").GetString().ShouldBe("tr1/" + ruleId);
        entries[0].GetProperty("outcome").GetString().ShouldBe(label);
        entries[0].GetProperty("from_state").GetString().ShouldBe("open");
        entries[0].GetProperty("to_state").GetString().ShouldBe("triaged");

        (await TasksAsync(
            world,
            EvaluateRules,
            $"payload->>'incident_id' = '{incident:D}' and state = 'done' and attempts = 1 "
            + $"and idempotency_key = '{IncidentTasks.RulesKey(world.Org, incident)}'")).ShouldBe(1);
    }

    private static async Task AssertRolledBackAttemptWritesNothingAsync(IngestTestWorld world, Guid incident)
    {
        await using (var rolledBack = await ContractScope.BeginAsync(world.Api, world.Org))
        {
            var result = await rolledBack.Resolve<EvaluateIncidentRulesHandler>()
                .Handle(new EvaluateIncidentRules(world.Project, world.RunId, incident), Token);
            result.IsSuccess.ShouldBeTrue();
            result.Value.ShouldBe(1);
        }

        await AssertNothingWrittenAsync(world, incident);
    }
}
