namespace Tenancy.IntegrationTests;

/// <summary>What one seeded incident looks like; the default is one that generation mints for.</summary>
/// <param name="Label">The current rule label, or null for none.</param>
/// <param name="LabelBeforeContext">Gives the label before the context is stored.</param>
/// <param name="Captured">Whether the incident has a stored context.</param>
/// <param name="Pinned">Whether the run pins the approved script.</param>
/// <param name="StepsWithLocator">How many script steps hold the locator that failed.</param>
/// <param name="EarlierTestId">A test id the first step used in an earlier approved revision.</param>
/// <param name="Locator">Whether the capture stored the locator that failed.</param>
/// <param name="LinkedTraceState">The state of a trace artifact linked to the capture, or null for none.</param>
/// <param name="OldName">The accessible name the script and the capture hold.</param>
internal sealed record DriftSpec(
    string? Label = "test_drift",
    bool LabelBeforeContext = false,
    bool Captured = true,
    bool Pinned = true,
    int StepsWithLocator = 1,
    string? EarlierTestId = null,
    bool Locator = true,
    string? LinkedTraceState = null,
    string OldName = HealingCandidateSeeder.OldName);

/// <summary>The rows behind one seeded incident.</summary>
internal sealed record DriftIncident(
    Guid Org,
    Guid Project,
    Guid Incident,
    Guid Run,
    Guid ScriptRevision,
    string ScriptContentHash);

/// <summary>
/// Seeds an incident whose step "click the button Save order" failed to find its element: the run and its failed
/// attempt, the captured context, the rule label and the approved script revision the run pins.
/// </summary>
internal static class HealingCandidateSeeder
{
    /// <summary>The context hash of every seeded incident.</summary>
    internal const string ContextHash = "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

    /// <summary>The accessible name of the button the script clicks.</summary>
    internal const string OldName = "Save order";

    /// <summary>Seeds into the one project of an organization that holds nothing else of a run or a script.</summary>
    internal static async Task<DriftIncident> SeedDriftIncidentAsync(
        PostgresTenancyFixture fixture,
        string database,
        Guid org,
        Guid project,
        DriftSpec? spec = null)
    {
        spec ??= new DriftSpec();
        var plan = await EvaluationPlanSeeder.SeedAsync(fixture, database, org, 1);
        var incident = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            database,
            $"""
            insert into public.case_attempt (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            select gen_random_uuid(), p.org_id, p.run_id, p.execution_key, rev.case_id, 1, 'failed', 'failed'
              from public.planned_execution p join public.test_revision rev on (rev.org_id, rev.id) = (p.org_id, p.case_revision_id)
             where p.org_id = '{org:D}' and p.run_id = '{plan.RunId:D}';
            insert into public.incident (id, org_id, project_id, run_id, attempt_id, case_id, case_revision_id, execution_key, engine)
            select '{incident:D}', a.org_id, '{project:D}', a.run_id, a.id, a.case_id, p.case_revision_id, a.execution_key, 'playwright'
              from public.case_attempt a join public.planned_execution p using (org_id, run_id, execution_key)
             where a.org_id = '{org:D}' and a.run_id = '{plan.RunId:D}';
            """);

        Guid? linkedTrace = null;
        if (spec.LinkedTraceState is { } traceState)
        {
            linkedTrace = Guid.CreateVersion7();
            await fixture.ExecuteAsync(
                database,
                $"""
                insert into public.artifact
                  (id, org_id, project_id, run_id, execution_key, attempt_no, attempt_id, kind, object_key,
                   media_type, checksum, sensitivity, scan_state, state)
                select '{linkedTrace:D}', i.org_id, i.project_id, i.run_id, i.execution_key, 1, i.attempt_id, 'trace',
                       'pending/{org:D}/{linkedTrace:D}', 'application/octet-stream',
                       'sha256:{new string('e', 64)}', 'normal', 'clean', '{traceState}'
                  from public.incident i
                 where i.id = '{incident:D}'
                """);
        }

        if (spec.LabelBeforeContext)
        {
            await LabelAsync(fixture, database, org, incident, spec.Label);
        }

        if (spec.Captured)
        {
            await CaptureAsync(fixture, database, incident, linkedTrace, spec);
        }

        if (!spec.LabelBeforeContext)
        {
            await LabelAsync(fixture, database, org, incident, spec.Label);
        }

        var (revision, contentHash) = await SeedScriptAsync(fixture, database, org, project, incident, spec);
        return new DriftIncident(org, project, incident, plan.RunId, revision, contentHash);
    }

    /// <summary>One <c>proposed</c> candidate of the incident, with a hash no generation produces.</summary>
    internal static async Task<Guid> SeedCandidateAsync(
        PostgresTenancyFixture fixture, string database, DriftIncident drift)
    {
        var id = Guid.CreateVersion7();
        var artifact = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            database,
            $$"""
            insert into public.artifact
              (id, org_id, project_id, kind, object_key, media_type, checksum, sensitivity, scan_state, state, bytes)
            values ('{{artifact:D}}', '{{drift.Org:D}}', '{{drift.Project:D}}', 'patch',
                    'org/{{drift.Org:D}}/project/{{drift.Project:D}}/input/{{artifact:D}}',
                    'application/json', '{{ContextHash}}', 'normal', 'clean', 'ready', 256);
            insert into public.healing_candidate
              (id, org_id, project_id, incident_id, strategy, candidate_hash, base_script_revision, base_content_hash,
               context_hash, rule_version, step_no, old_locator, new_locator, patch_artifact_id, uniqueness, confidence,
               retrieval_refs, expires_at)
            values ('{{id:D}}', '{{drift.Org:D}}', '{{drift.Project:D}}', '{{drift.Incident:D}}', 'testid',
                    'sha256:' || md5('{{id:D}}') || md5('x{{id:D}}'), '{{drift.ScriptRevision:D}}',
                    '{{drift.ScriptContentHash}}', '{{ContextHash}}', 'locator-rules-v1', 1,
                    '{"strategy":"role","exact":true,"role":"button","name":"Save order"}',
                    '{"strategy":"testid","exact":false,"value":"seeded"}',
                    '{{artifact:D}}', 'not_proven', 0.500, '[]', now() + interval '72 hours');
            """);
        return id;
    }

    private static async Task LabelAsync(
        PostgresTenancyFixture fixture, string database, Guid org, Guid incident, string? label)
    {
        if (label is null)
        {
            return;
        }

        await fixture.ExecuteAsync(
            database,
            $"""
            insert into public.incident_label (id, org_id, incident_id, label, label_source, rule_id, rule_version, evidence_refs)
            values (gen_random_uuid(), '{org:D}', '{incident:D}', '{label}', 'rule', 'seeded', 'tr1', '[]')
            """);
    }

    private static Task CaptureAsync(
        PostgresTenancyFixture fixture, string database, Guid incident, Guid? linkedTrace, DriftSpec spec)
    {
        var fields = spec.Locator
            ? "locator_strategy = 'role', old_locator = 'button', old_locator_name = " + Literal(spec.OldName)
                + ", locator_action = 'click', "
            : string.Empty;
        var trace = linkedTrace is { } artifact ? $"trace_artifact_id = '{artifact:D}', " : string.Empty;
        return fixture.ExecuteAsync(
            database,
            $"""
            update public.incident i
               set error_class = 'locator_not_found', {fields}{trace}suite_revision_id = r.suite_revision_id,
                   environment_revision_id = r.environment_revision_id, content_hash = '{ContextHash}',
                   redaction_report_hash = '{ContextHash}', context_missing = '[]'
              from public.run r
             where r.org_id = i.org_id and r.id = i.run_id and i.id = '{incident:D}'
            """);
    }

    private static string Literal(string text) => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";

    private static async Task<(Guid Revision, string ContentHash)> SeedScriptAsync(
        PostgresTenancyFixture fixture,
        string database,
        Guid org,
        Guid project,
        Guid incident,
        DriftSpec spec)
    {
        var (manual, author) = await SeedManualCaseAsync(fixture, database, org, project);

        if (spec.EarlierTestId is { } testId)
        {
            await SeedRevisionAsync(
                fixture, database, incident, manual, author, "interval '1 day'",
                [$"(1, 'testid', '{testId}', null)"]);
        }

        var steps = Enumerable.Range(1, spec.StepsWithLocator)
            .Select(step => $"({step}, 'role', 'button', {Literal(spec.OldName)})")
            .ToArray();
        var (script, revision) = await SeedRevisionAsync(
            fixture, database, incident, manual, author, "interval '0'", steps);
        var contentHash = await fixture.ScalarAsync<string>(
            database, $"select content_hash from public.script_revision where id = '{revision:D}'");

        if (spec.Pinned)
        {
            await fixture.ExecuteAsync(
                database,
                $"""
                insert into public.script_run_pin (org_id, project_id, run_id, script_id, content_hash)
                select org_id, project_id, run_id, '{script:D}', '{contentHash}'
                  from public.incident where id = '{incident:D}'
                """);
        }

        return (revision, contentHash);
    }

    private static async Task<(Guid Manual, Guid Author)> SeedManualCaseAsync(
        PostgresTenancyFixture fixture, string database, Guid org, Guid project)
    {
        var author = Guid.CreateVersion7();
        var node = Guid.CreateVersion7();
        var item = Guid.CreateVersion7();
        var manual = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            database,
            $$"""
            insert into public.membership (id, org_id, invited_email)
            values ('{{author:D}}', '{{org:D}}', 'author-{{author:N}}@example.test');
            insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position)
            values ('{{node:D}}', '{{org:D}}', '{{project:D}}', null, 'module', 'Node', 0);
            insert into public.checklist_item (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
            values ('{{item:D}}', '{{org:D}}', '{{project:D}}', '{{node:D}}', 'Item', 'high', 'active', 'manual', 0);
            insert into public.manual_test_case (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
            values ('{{manual:D}}', '{{org:D}}', '{{project:D}}', '{{item:D}}', 'SC-0001', 'Case', '{}'::jsonb, 'high', 'approved', 'manual');
            """);
        return (manual, author);
    }

    private static async Task<(Guid Script, Guid Revision)> SeedRevisionAsync(
        PostgresTenancyFixture fixture,
        string database,
        Guid incident,
        Guid manual,
        Guid author,
        string approvedAgo,
        string[] steps)
    {
        var script = Guid.CreateVersion7();
        var revision = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            database,
            $"""
            insert into public.generated_script
              (id, org_id, project_id, manual_test_case_id, manual_case_version_no, test_case_id, environment_name,
               environment_url_hash, state, content, content_hash, lint_state, bound_count, unbound_count,
               not_applicable_count, created_by)
            select '{script:D}', i.org_id, i.project_id, '{manual:D}', 1, i.case_id, 'staging', '{ContextHash}', 'draft',
                   c.content, 'sha256:' || encode(sha256(convert_to(c.content, 'UTF8')), 'hex'), 'unavailable',
                   {steps.Length}, 0, 0, '{author:D}'
              from public.incident i, (select '// script {script:D}'::text as content) c
             where i.id = '{incident:D}';
            insert into public.generated_script_step
              (id, org_id, project_id, script_id, step_no, binding_state, binding_source, locator_strategy,
               locator_value, locator_name, pre_action_check)
            select gen_random_uuid(), g.org_id, g.project_id, g.id, s.step_no, 'bound', 'rules', s.strategy, s.value,
                   s.name, jsonb_build_object('exists', true, 'unique', true, 'visible', true, 'enabled', true)
              from public.generated_script g,
                   (values {string.Join(", ", steps)}) as s(step_no, strategy, value, name)
             where g.id = '{script:D}';
            insert into public.script_revision
              (id, org_id, project_id, script_id, manual_test_case_id, manual_case_version_no, test_case_id, content,
               content_hash, lint_state, approved_by, approved_at)
            select '{revision:D}', org_id, project_id, id, manual_test_case_id, manual_case_version_no, test_case_id,
                   content, content_hash, lint_state, created_by, now() - {approvedAgo}
              from public.generated_script where id = '{script:D}';
            """);
        return (script, revision);
    }
}
