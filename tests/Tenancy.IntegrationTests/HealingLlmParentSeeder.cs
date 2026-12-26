namespace Tenancy.IntegrationTests;

/// <summary>
/// The real parents a ledger row or a healing candidate names (0207 made both references foreign keys), written by
/// the owner role: an incident with its run and attempt, an approved script revision, a patch artifact and a candidate.
/// </summary>
internal static class HealingLlmParentSeeder
{
    /// <summary>One proposed candidate. Parameters follow <see cref="CandidateParameters"/>.</summary>
    internal const string InsertCandidateSql =
        """
        insert into public.healing_candidate
            (id, org_id, project_id, incident_id, strategy, candidate_hash, base_script_revision, base_content_hash,
             context_hash, rule_version, step_no, old_locator, new_locator, patch_artifact_id, uniqueness, confidence,
             expires_at)
        values (@id, @org_id, @project_id, @incident_id, 'role', @candidate_hash, @revision_id, @hash, @hash,
                'locator-rules-v1', 1, '{"strategy":"css"}'::jsonb, '{"strategy":"role"}'::jsonb, @artifact_id,
                'proven', 0.5, now() + interval '1 day')
        """;

    private static readonly string Hash = "sha256:" + new string('a', 64);

    /// <summary>The approved script revision and patch artifact a candidate of one project points at.</summary>
    internal sealed record CandidateBase(Guid RevisionId, Guid ArtifactId);

    internal static (string Name, object Value)[] CandidateParameters(
        Guid id, Guid org, Guid project, Guid incident, CandidateBase parents, string? candidateHash = null) =>
    [
        ("id", id),
        ("org_id", org),
        ("project_id", project),
        ("incident_id", incident),
        ("candidate_hash", candidateHash ?? NewHash()),
        ("revision_id", parents.RevisionId),
        ("hash", Hash),
        ("artifact_id", parents.ArtifactId),
    ];

    internal static string NewHash() => "sha256:" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

    /// <summary>One open incident of the org's first project, with a run and a failed attempt of its own.</summary>
    internal static async Task<Guid> SeedIncidentAsync(
        PostgresTenancyFixture fixture, string database, Guid org, Guid project)
    {
        var plan = await PlannedExecutionSeeder.SeedPlanAsync(fixture, database, org, 1);
        var execution = plan.Executions[0];
        var attempt = Guid.CreateVersion7();
        var incident = Guid.CreateVersion7();

        await using var scope = await TenantScope.BeginAsync(fixture.OwnerConnectionString(database));
        await scope.ExecuteAsync(
            """
            insert into public.case_attempt
                (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            values (@id, @org_id, @run_id, @execution_key, @case_id, 1, 'failed', 'failed')
            """,
            ("id", attempt), ("org_id", org), ("run_id", plan.RunId),
            ("execution_key", execution.ExecutionKey), ("case_id", execution.CaseId));
        await scope.ExecuteAsync(
            """
            insert into public.incident
                (id, org_id, project_id, run_id, attempt_id, case_id, case_revision_id, execution_key, engine)
            values (@id, @org_id, @project_id, @run_id, @attempt_id, @case_id, @case_revision_id, @execution_key, 'playwright')
            """,
            ("id", incident), ("org_id", org), ("project_id", project), ("run_id", plan.RunId),
            ("attempt_id", attempt), ("execution_key", execution.ExecutionKey),
            ("case_id", execution.CaseId), ("case_revision_id", execution.CaseRevisionId));
        await scope.CommitAsync();
        return incident;
    }

    /// <summary>A draft script with one approved revision, and one run-less patch artifact.</summary>
    internal static async Task<CandidateBase> SeedBaseAsync(
        PostgresTenancyFixture fixture, string database, Guid org, Guid project)
    {
        var member = Guid.CreateVersion7();
        var node = Guid.CreateVersion7();
        var item = Guid.CreateVersion7();
        var manualCase = Guid.CreateVersion7();
        var script = Guid.CreateVersion7();
        var parents = new CandidateBase(Guid.CreateVersion7(), Guid.CreateVersion7());

        await using var scope = await TenantScope.BeginAsync(fixture.OwnerConnectionString(database));
        await scope.ExecuteAsync(
            "insert into public.membership (id, org_id, invited_email) values (@id, @org_id, @email)",
            ("id", member), ("org_id", org), ("email", $"{member:N}@example.test"));
        await scope.ExecuteAsync(
            "insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position) "
            + "values (@id, @org_id, @project_id, null, 'module', 'Node', @position)",
            ("id", node), ("org_id", org), ("project_id", project), ("position", Random.Shared.Next(1000, int.MaxValue)));
        await scope.ExecuteAsync(
            "insert into public.checklist_item (id, org_id, project_id, feature_node_id, title, priority, state, source, position) "
            + "values (@id, @org_id, @project_id, @node, 'Item', 'high', 'active', 'manual', 0)",
            ("id", item), ("org_id", org), ("project_id", project), ("node", node));
        await scope.ExecuteAsync(
            "insert into public.manual_test_case (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source) "
            + "values (@id, @org_id, @project_id, @item, @code, 'Case', '{}'::jsonb, 'high', 'approved', 'manual')",
            ("id", manualCase), ("org_id", org), ("project_id", project), ("item", item), ("code", $"HC-{Random.Shared.Next(100, int.MaxValue)}"));
        await scope.ExecuteAsync(
            """
            insert into public.generated_script
                (id, org_id, project_id, manual_test_case_id, manual_case_version_no, environment_name,
                 environment_url_hash, state, content, content_hash, lint_state, bound_count, unbound_count,
                 not_applicable_count, created_by)
            values (@id, @org_id, @project_id, @case_id, 1, 'staging', @hash, 'draft', '// evidgate.script: probe', @hash,
                    'unavailable', 1, 0, 0, @member)
            """,
            ("id", script), ("org_id", org), ("project_id", project), ("case_id", manualCase), ("hash", Hash), ("member", member));
        await scope.ExecuteAsync(
            """
            insert into public.script_revision
                (id, org_id, project_id, script_id, manual_test_case_id, manual_case_version_no, content,
                 content_hash, lint_state, approved_by)
            values (@id, @org_id, @project_id, @script_id, @case_id, 1, '// evidgate.script: probe', @hash,
                    'unavailable', @member)
            """,
            ("id", parents.RevisionId), ("org_id", org), ("project_id", project), ("script_id", script),
            ("case_id", manualCase), ("hash", Hash), ("member", member));
        await scope.ExecuteAsync(
            """
            insert into public.artifact
                (id, org_id, project_id, kind, object_key, media_type, bytes, checksum, sensitivity, scan_state, state)
            values (@id, @org_id, @project_id, 'patch', @object_key, 'application/json', 10, @hash,
                    'sensitive', 'pending', 'ready')
            """,
            ("id", parents.ArtifactId), ("org_id", org), ("project_id", project),
            ("object_key", $"org/{org:D}/project/{project:D}/input/{parents.ArtifactId:D}"), ("hash", Hash));
        await scope.CommitAsync();
        return parents;
    }

    /// <summary>An incident of the project is given one proposed candidate; returns its id.</summary>
    internal static async Task<Guid> SeedCandidateAsync(
        PostgresTenancyFixture fixture, string database, Guid org, Guid project, Guid incident)
    {
        var parents = await SeedBaseAsync(fixture, database, org, project);
        var id = Guid.CreateVersion7();

        await using var scope = await TenantScope.BeginAsync(fixture.OwnerConnectionString(database));
        await scope.ExecuteAsync(InsertCandidateSql, CandidateParameters(id, org, project, incident, parents));
        await scope.CommitAsync();
        return id;
    }
}
