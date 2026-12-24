using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Domain;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

// The rule first-label path on real PostgreSQL: one current label per incident, human precedence, an append-only
// history, typed evidence pointers, and no failure text in anything a label writes.
public sealed partial class IncidentRecordingTests
{
    private const string ClickFailure = "Error: locator.click: Timeout 30000ms exceeded.";
    private const string ClickLocator = """{"strategy":"css","value":"#save","action":"click","match":"none"}""";

    [Fact]
    public async Task one_current_label_per_incident()
    {
        await using var first = await SeedCapturedIncidentAsync(ClickFailure, ClickLocator);
        await TwoRuleSessionsAsync(first.World, first.Incident);

        await using var second = await SeedCapturedIncidentAsync(ClickFailure, ClickLocator);
        await UncommittedHumanRowAsync(second.World, second.Incident);
    }

    [Fact]
    public async Task human_row_stays_current_when_rule_task_arrives()
    {
        await using var seeded = await SeedCapturedIncidentAsync(ClickFailure, ClickLocator);
        var world = seeded.World;
        var humanId = Guid.CreateVersion7();
        await using (var seed = await TenantScope.BeginAsync(fixture.OwnerConnectionString(world.Database), world.Org))
        {
            (await InsertHumanLabelAsync(seed, world.Org, seeded.Incident, humanId, "product_defect")).ShouldBe(1);
            await seed.CommitAsync();
        }

        (await EvaluateAsync(world, seeded.Incident)).ShouldBe(0);
        (await CountAsync(world, "incident_label")).ShouldBe(1);
        (await CountAsync(
            world, "incident_label",
            $"id='{humanId}' and superseded_by is null and label_source='human' and label='product_defect'")).ShouldBe(1);
        (await CountAsync(world, "audit_log", $"action='incident.labeled' and object_id='{seeded.Incident}'")).ShouldBe(0);
        await AssertHumanRowCannotBeSupersededByRuleAsync(world, seeded.Incident, humanId);
    }

    [Fact]
    public async Task label_history_is_append_only()
    {
        await using var first = await SeedTwoCapturedIncidentsAsync();
        await using var foreign = await SeedCapturedIncidentAsync(ClickFailure, ClickLocator);
        var ids = await SeedHistoryAsync(first, foreign);
        foreach (var asOwner in new[] { false, true })
        {
            await AssertHistoryRefusedAsync(first.World, ids, asOwner);
        }
    }

    [Fact]
    public async Task rule_label_carries_evidence_refs()
    {
        await using var seeded = await SeedCapturedIncidentAsync(ClickFailure, ClickLocator, trace: true);
        (await EvaluateAsync(seeded.World, seeded.Incident)).ShouldBe(1);
        var label = JsonDocument.Parse(await fixture.ScalarAsync<string>(
            seeded.World.Database,
            $"select jsonb_build_object('label', label, 'source', label_source, 'rule_id', rule_id, "
            + $"'rule_version', rule_version, 'reason', reason, 'created_by', created_by, 'evidence', evidence_refs)::text "
            + $"from public.incident_label where org_id = '{seeded.World.Org:D}' and incident_id = '{seeded.Incident:D}' "
            + "and superseded_by is null")).RootElement;
        label.GetProperty("label").GetString().ShouldBe(IncidentLabels.TestDrift);
        label.GetProperty("source").GetString().ShouldBe(IncidentLabelSources.Rule);
        label.GetProperty("rule_id").GetString().ShouldBe("locator_missing_on_action");
        label.GetProperty("rule_version").GetString().ShouldBe(IncidentTriageRules.Version);
        label.GetProperty("reason").ValueKind.ShouldBe(JsonValueKind.Null);
        label.GetProperty("created_by").ValueKind.ShouldBe(JsonValueKind.Null);
        var refs = label.GetProperty("evidence").EnumerateArray().ToList();
        seeded.Trace.HasValue.ShouldBeTrue();
        var trace = seeded.Trace!.Value;
        (string, string)[] expected =
        [
            ("incident_context", seeded.Incident.ToString("D")),
            ("attempt", seeded.Attempt.ToString("D")),
            ("artifact", trace.ToString("D")),
            ("rule", "tr1/locator_missing_on_action"),
        ];
        refs.Count.ShouldBe(expected.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            refs[i].EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)
                .ShouldBe(["id", "type"]);
            refs[i].GetProperty("type").GetString().ShouldBe(expected[i].Item1);
            refs[i].GetProperty("id").GetString().ShouldBe(expected[i].Item2);
        }

        await AssertEvidenceRefusalsAsync(seeded.World, seeded.Incident);
    }

    [Fact]
    public async Task rule_label_carries_no_failure_text_in_evidence_audit_logs_or_metric_tags()
    {
        var logs = new ContextLogSink();
        await using var world = await StartWithLogsAsync(1, logs);
        var value = "locatorsentinelzq"; // a role lookup: the only strategy that carries an accessible name
        var name = "Name sentinel 4c8e";
        var detail = "ErrorDetail sentinel 91af";
        var attempt = await AttemptAsync(world, 0, 1, "failed");
        await SeedProducerSlotAsync(world);
        await InsertFinishedEventAsync(
            world, 0, attempt, $"{ClickFailure}\n{detail}",
            JsonSerializer.Serialize(new { strategy = "role", value, name, action = "click", match = "none" }), 1);
        await FreezeAsync(world, 1);
        (await RecordAsync(world, 1)).ShouldBe(1);
        var incident = await IncidentIdOfAttemptAsync(world, attempt);
        (await CaptureAsync(world, incident)).ShouldBe(1);
        using var telemetry = new ContextTelemetry();
        (await EvaluateAsync(world, incident)).ShouldBe(1);

        var incidentJson = await IncidentJsonAsync(world, incident);
        incidentJson.ShouldContain(value, Case.Sensitive);
        incidentJson.ShouldContain(name, Case.Sensitive);
        var labelJson = await fixture.ScalarAsync<string>(
            world.Database,
            $"select to_jsonb(l)::text from public.incident_label l where org_id = '{world.Org:D}' and incident_id = '{incident:D}'");
        var audits = await fixture.ScalarAsync<string>(
            world.Database,
            $"select coalesce(jsonb_agg(to_jsonb(a)), '[]'::jsonb)::text from public.audit_log a "
            + $"where a.org_id = '{world.Org:D}' and a.action = 'incident.labeled'");
        var logText = string.Join('\n', logs.Lines);
        var activityText = string.Join('\n', telemetry.Activities);
        var metricText = string.Join('\n', telemetry.Metrics);
        metricText.ShouldContain(EvidgateTelemetry.IncidentLabeledMetricName);
        metricText.ShouldContain("label=test_drift");
        metricText.ShouldContain("source=rule");
        activityText.ShouldContain(nameof(EvaluateIncidentRules), Case.Sensitive);
        foreach (var sentinel in new[] { detail, value, name })
        {
            labelJson.ShouldNotContain(sentinel, Case.Sensitive, "the label row carries no failure text");
            audits.ShouldNotContain(sentinel, Case.Sensitive, "the audit row carries no failure text");
            logText.ShouldNotContain(sentinel, Case.Sensitive, "no log record carries failure text");
            activityText.ShouldNotContain(sentinel, Case.Sensitive, "no activity carries failure text");
            metricText.ShouldNotContain(sentinel, Case.Sensitive, "no metric tag carries failure text");
        }

        // A repeat writes nothing, so it counts nothing either.
        var counted = telemetry.Metrics.Count(line => line.Contains(EvidgateTelemetry.IncidentLabeledMetricName));
        (await EvaluateAsync(world, incident)).ShouldBe(0);
        telemetry.Metrics.Count(line => line.Contains(EvidgateTelemetry.IncidentLabeledMetricName)).ShouldBe(counted);
    }

    private async Task TwoRuleSessionsAsync(World world, Guid incident)
    {
        var command = new EvaluateIncidentRules(world.Project, world.Plan.RunId, incident);
        await using var first = await ContractScope.BeginAsync(world.Api, world.Org);
        var held = await first.Resolve<EvaluateIncidentRulesHandler>().Handle(command, Ct);
        held.IsSuccess.ShouldBeTrue();
        held.Value.ShouldBe(1);
        var holderPid = await first.Resolve<ITenantDb>().ScalarAsync<int>("select pg_backend_pid()", null, Ct);

        var cancellation = Ct;
        Task<(bool Success, int Value)> secondTask;
        using (ExecutionContext.SuppressFlow())
        {
            secondTask = Task.Run(
                async () =>
                {
                    await using var second = await ContractScope.BeginAsync(world.Api, world.Org);
                    var result = await second.Resolve<EvaluateIncidentRulesHandler>().Handle(command, cancellation);
                    await second.CommitAsync();
                    return (result.IsSuccess, result.Value);
                },
                cancellation);
        }

        await WaitForHolderWaiterAsync(world, holderPid, secondTask);
        await first.CommitAsync();
        var secondResult = await secondTask;
        secondResult.Success.ShouldBeTrue();
        secondResult.Value.ShouldBe(0);
        (await CountAsync(world, "incident_label", $"incident_id='{incident}' and superseded_by is null")).ShouldBe(1);
        (await CountAsync(world, "incident_label", $"incident_id='{incident}' and label='test_drift' and label_source='rule'")).ShouldBe(1);
        (await CountAsync(world, "audit_log", $"action='incident.labeled' and object_id='{incident}'")).ShouldBe(1);
        (await fixture.ScalarAsync<string>(world.Database, $"select state from public.incident where id = '{incident:D}'"))
            .ShouldBe("triaged");
    }

    private async Task UncommittedHumanRowAsync(World world, Guid incident)
    {
        await using var owner = await TenantScope.BeginAsync(fixture.OwnerConnectionString(world.Database), world.Org);
        var holderPid = await owner.ScalarAsync<int>("select pg_backend_pid()");
        var humanId = Guid.CreateVersion7();
        (await InsertHumanLabelAsync(owner, world.Org, incident, humanId, "product_defect")).ShouldBe(1);
        var command = new EvaluateIncidentRules(world.Project, world.Plan.RunId, incident);

        var cancellation = Ct;
        Task<(bool Success, int Value)> ruleTask;
        using (ExecutionContext.SuppressFlow())
        {
            ruleTask = Task.Run(
                async () =>
                {
                    await using var scope = await ContractScope.BeginAsync(world.Api, world.Org);
                    var result = await scope.Resolve<EvaluateIncidentRulesHandler>().Handle(command, cancellation);
                    await scope.CommitAsync();
                    return (result.IsSuccess, result.Value);
                },
                cancellation);
        }

        await WaitForHolderWaiterAsync(world, holderPid, ruleTask);
        await owner.CommitAsync();
        var outcome = await ruleTask;
        outcome.Success.ShouldBeTrue();
        outcome.Value.ShouldBe(0);
        (await CountAsync(world, "incident_label", $"incident_id='{incident}' and superseded_by is null")).ShouldBe(1);
        (await CountAsync(
            world, "incident_label", $"id='{humanId}' and label_source='human' and label='product_defect' and superseded_by is null"))
            .ShouldBe(1);
        (await CountAsync(world, "incident_label", "label_source='rule'")).ShouldBe(0);
        (await CountAsync(world, "audit_log", $"action='incident.labeled' and object_id='{incident}'")).ShouldBe(0);
        (await CountAsync(world, "incident", $"id='{incident}' and state='open'")).ShouldBe(1);
    }

    private async Task AssertHumanRowCannotBeSupersededByRuleAsync(World world, Guid incident, Guid humanRow)
    {
        foreach (var asOwner in new[] { false, true })
        {
            await using var scope = await TenantScope.BeginAsync(
                asOwner ? fixture.OwnerConnectionString(world.Database) : fixture.AppConnectionString(world.Database),
                world.Org);
            await scope.ExecuteAsync("savepoint before_supersede");
            var ruleId = Guid.CreateVersion7();
            (await scope.ExecuteAsync(
                "update public.incident_label set superseded_by = @rule_id where org_id = @org_id and id = @human_row",
                ("rule_id", ruleId), ("org_id", world.Org), ("human_row", humanRow))).ShouldBe(1);
            (await InsertRuleLabelAsync(scope, world.Org, incident, ruleId, "no_rule")).ShouldBe(1);
            var error = await scope.CaptureErrorAsync("set constraints incident_label_supersede_guard immediate");
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
            error.ConstraintName.ShouldBe("incident_label_supersede_guard");
            await scope.ExecuteAsync("rollback to savepoint before_supersede");
        }
    }

    private sealed record HistoryIds(Guid Superseded, Guid Current, Guid OtherIncident, Guid Foreign);

    private sealed record TwoCaptured(World World, Guid First, Guid Second) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => World.DisposeAsync();
    }

    private async Task<HistoryIds> SeedHistoryAsync(TwoCaptured first, CapturedWorld foreign)
    {
        var world = first.World;
        var superseded = Guid.CreateVersion7();
        var current = Guid.CreateVersion7();
        var otherIncident = Guid.CreateVersion7();
        var foreignRow = Guid.CreateVersion7();
        await using (var app = await TenantScope.BeginAsync(fixture.AppConnectionString(world.Database), world.Org))
        {
            (await InsertRuleLabelAsync(app, world.Org, first.First, superseded, "locator_missing_on_action")).ShouldBe(1);
            (await app.ExecuteAsync(
                "update public.incident_label set superseded_by = @current where org_id = @org_id and id = @superseded",
                ("current", current), ("org_id", world.Org), ("superseded", superseded))).ShouldBe(1);
            (await InsertRuleLabelAsync(app, world.Org, first.First, current, "locator_missing_on_action")).ShouldBe(1);
            (await InsertRuleLabelAsync(app, world.Org, first.Second, otherIncident, "no_rule")).ShouldBe(1);
            await app.CommitAsync();
        }

        await using (var other = await TenantScope.BeginAsync(
            fixture.AppConnectionString(foreign.World.Database), foreign.World.Org))
        {
            (await InsertRuleLabelAsync(other, foreign.World.Org, foreign.Incident, foreignRow, "no_rule")).ShouldBe(1);
            await other.CommitAsync();
        }

        return new HistoryIds(superseded, current, otherIncident, foreignRow);
    }

    private async Task AssertHistoryRefusedAsync(World world, HistoryIds ids, bool asOwner)
    {
        await using var scope = await TenantScope.BeginAsync(
            asOwner ? fixture.OwnerConnectionString(world.Database) : fixture.AppConnectionString(world.Database),
            world.Org);
        var state = asOwner ? PostgresErrorCodes.CheckViolation : PostgresErrorCodes.InsufficientPrivilege;
        var constraint = asOwner ? "incident_label_append_only" : null;
        await AssertRefusedAsync(
            scope,
            "update public.incident_label set label = 'product_defect' where org_id = @org_id and id = @id",
            state, constraint, ("org_id", world.Org), ("id", ids.Current));
        await AssertRefusedAsync(
            scope,
            "update public.incident_label set reason = 'changed' where org_id = @org_id and id = @id",
            state, constraint, ("org_id", world.Org), ("id", ids.Current));
        await AssertRefusedAsync(
            scope,
            "delete from public.incident_label where org_id = @org_id and id = @id",
            state, constraint, ("org_id", world.Org), ("id", ids.Current));
        await AssertSupersessionRefusedAsync(scope, world, ids);
    }

    private static async Task AssertSupersessionRefusedAsync(TenantScope scope, World world, HistoryIds ids)
    {
        // A row that is already superseded cannot be superseded a second time.
        await AssertRefusedAsync(
            scope,
            "update public.incident_label set superseded_by = @other where org_id = @org_id and id = @id",
            PostgresErrorCodes.CheckViolation, "incident_label_append_only",
            ("other", ids.OtherIncident), ("org_id", world.Org), ("id", ids.Superseded));

        // Replacing the current row by another incident's row is refused at the deferred guard.
        await scope.ExecuteAsync("savepoint before_cross_incident");
        (await scope.ExecuteAsync(
            "update public.incident_label set superseded_by = @other where org_id = @org_id and id = @id",
            ("other", ids.OtherIncident), ("org_id", world.Org), ("id", ids.Current))).ShouldBe(1);
        var crossIncident = await scope.CaptureErrorAsync("set constraints incident_label_supersede_guard immediate");
        crossIncident.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        crossIncident.ConstraintName.ShouldBe("incident_label_supersede_guard");
        await scope.ExecuteAsync("rollback to savepoint before_cross_incident");

        // A row never replaces itself, and never an earlier row of its own incident.
        await AssertRefusedAsync(
            scope,
            "update public.incident_label set superseded_by = id where org_id = @org_id and id = @id",
            PostgresErrorCodes.CheckViolation, "incident_label_append_only",
            ("org_id", world.Org), ("id", ids.Current));
        await scope.ExecuteAsync("savepoint before_backwards");
        (await scope.ExecuteAsync(
            "update public.incident_label set superseded_by = @other where org_id = @org_id and id = @id",
            ("other", ids.Superseded), ("org_id", world.Org), ("id", ids.Current))).ShouldBe(1);
        var backwards = await scope.CaptureErrorAsync("set constraints incident_label_supersede_guard immediate");
        backwards.ConstraintName.ShouldBe("incident_label_supersede_guard");
        await scope.ExecuteAsync("rollback to savepoint before_backwards");

        // Replacing it by another org's row fails the composite foreign key.
        await scope.ExecuteAsync("savepoint before_cross_org");
        (await scope.ExecuteAsync(
            "update public.incident_label set superseded_by = @foreign where org_id = @org_id and id = @id",
            ("foreign", ids.Foreign), ("org_id", world.Org), ("id", ids.Current))).ShouldBe(1);
        var crossOrg = await scope.CaptureErrorAsync("set constraints all immediate");
        crossOrg.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        crossOrg.ConstraintName.ShouldBe("incident_label_superseded_by_fk");
        await scope.ExecuteAsync("rollback to savepoint before_cross_org");
    }

    private static async Task AssertRefusedAsync(
        TenantScope scope,
        string sql,
        string sqlState,
        string? constraint,
        params (string Name, object Value)[] parameters)
    {
        await scope.ExecuteAsync("savepoint before_refusal");
        var error = await scope.CaptureErrorAsync(sql, parameters);
        error.SqlState.ShouldBe(sqlState);
        if (constraint is not null)
        {
            error.ConstraintName.ShouldBe(constraint);
        }

        await scope.ExecuteAsync("rollback to savepoint before_refusal");
        await scope.ExecuteAsync("release savepoint before_refusal");
    }

    private async Task AssertEvidenceRefusalsAsync(World world, Guid incident)
    {
        (string Evidence, string Source, string? Reason, bool ByHuman, string Constraint)[] cases =
        [
            ("""[{"type":"error_text","id":"019f0000-0000-7000-8000-000000000001"}]""", "model", null, false,
                "incident_label_evidence_check"),
            ("""[{"type":"attempt","id":"019f0000-0000-7000-8000-000000000001","text":"secret"}]""", "model", null, false,
                "incident_label_evidence_check"),
            ("""[{"type":"artifact","id":"checkout-submit-button"}]""", "model", null, false, "incident_label_evidence_check"),
            ("""[{"type":"rule","id":"checkout-submit"}]""", "model", null, false, "incident_label_evidence_check"),
            ("""[[{"type":"attempt","id":"019f0000-0000-7000-8000-000000000001"}]]""", "model", null, false,
                "incident_label_evidence_check"),
            ("""[{"type":"attempt","id":"an error text"}]""", "model", null, false, "incident_label_evidence_check"),
            ("[]", "human", new string('x', 501), true, "incident_label_reason_check"),
        ];
        foreach (var (evidence, source, reason, byHuman, constraint) in cases)
        {
            await using var scope = await TenantScope.BeginAsync(fixture.AppConnectionString(world.Database), world.Org);
            var error = await scope.CaptureErrorAsync(
                """
                insert into public.incident_label
                  (id, org_id, incident_id, label, label_source, rule_id, rule_version, evidence_refs, reason, created_by)
                values (@id, @org_id, @incident_id, 'unknown', @source, null, null, @evidence::jsonb, @reason::text,
                        @created_by::uuid)
                """,
                ("id", Guid.CreateVersion7()), ("org_id", world.Org), ("incident_id", incident),
                ("source", source), ("evidence", evidence), ("reason", (object?)reason ?? DBNull.Value),
                ("created_by", byHuman ? (object)Guid.CreateVersion7() : DBNull.Value));
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation, evidence);
            error.ConstraintName.ShouldBe(constraint, evidence);
        }
    }

    private async Task<TwoCaptured> SeedTwoCapturedIncidentsAsync()
    {
        var world = await StartAsync(2);
        var attempts = new[]
        {
            await AttemptAsync(world, 0, 1, "failed"),
            await AttemptAsync(world, 1, 1, "failed"),
        };
        await SeedProducerSlotAsync(world);
        for (var i = 0; i < attempts.Length; i++)
        {
            await InsertFinishedEventAsync(world, i, attempts[i], ClickFailure, ClickLocator, i + 1);
        }

        await FreezeAsync(world, 1);
        (await RecordAsync(world, 1)).ShouldBe(2);
        var incidents = new Guid[attempts.Length];
        for (var i = 0; i < attempts.Length; i++)
        {
            incidents[i] = await IncidentIdOfAttemptAsync(world, attempts[i]);
            (await CaptureAsync(world, incidents[i])).ShouldBe(1);
        }

        return new TwoCaptured(world, incidents[0], incidents[1]);

    }
    private static async Task<int> EvaluateAsync(World world, Guid incident)
    {
        await using var scope = await ContractScope.BeginAsync(world.Api, world.Org);
        var result = await scope.Resolve<EvaluateIncidentRulesHandler>()
            .Handle(new EvaluateIncidentRules(world.Project, world.Plan.RunId, incident), Ct);
        result.IsSuccess.ShouldBeTrue();
        await scope.CommitAsync();
        return result.Value;
    }

    private sealed record CapturedWorld(World World, Guid Incident, Guid Attempt, Guid? Trace) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => World.DisposeAsync();
    }

    private async Task<CapturedWorld> SeedCapturedIncidentAsync(
        string errorSummary, string? failedLocatorJson = null, bool trace = false)
    {
        var world = await StartAsync(1);
        var attempt = await AttemptAsync(world, 0, 1, "failed");
        await SeedProducerSlotAsync(world);
        await InsertFinishedEventAsync(world, 0, attempt, errorSummary, failedLocatorJson, 1);
        Guid? traceId = null;
        if (trace)
        {
            traceId = await SeedArtifactAsync(
                world, world.Org, world.Project, world.Plan.Executions[0].ExecutionKey, 1, attempt, "trace", "ready");
        }

        await FreezeAsync(world, 1);
        (await RecordAsync(world, 1)).ShouldBe(1);
        var incident = await IncidentIdOfAttemptAsync(world, attempt);
        (await CaptureAsync(world, incident)).ShouldBe(1);
        return new CapturedWorld(world, incident, attempt, traceId);
    }

    private static async Task<int> InsertHumanLabelAsync(
        TenantScope scope, Guid org, Guid incident, Guid id, string label)
    {
        var author = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            "insert into public.membership (id, org_id, invited_email) values (@id, @org_id, @email)",
            ("id", author), ("org_id", org), ("email", $"labeller-{author:N}@example.test"));
        return await scope.ExecuteAsync(
            """
            insert into public.incident_label (id, org_id, incident_id, label, label_source, evidence_refs, created_by)
            values (@id, @org_id, @incident_id, @label, 'human', '[]'::jsonb, @created_by)
            """,
            ("id", id), ("org_id", org), ("incident_id", incident), ("label", label), ("created_by", author));
    }

    private static Task<int> InsertRuleLabelAsync(
        TenantScope scope, Guid org, Guid incident, Guid id, string ruleId) =>
        scope.ExecuteAsync(
            """
            insert into public.incident_label (id, org_id, incident_id, label, label_source, rule_id, rule_version, evidence_refs)
            values (@id, @org_id, @incident_id, 'unknown', 'rule', @rule_id, 'tr1', '[]'::jsonb)
            """,
            ("id", id), ("org_id", org), ("incident_id", incident), ("rule_id", ruleId));
}
