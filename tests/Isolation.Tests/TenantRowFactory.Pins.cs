namespace Isolation.Tests;

internal sealed partial class TenantRowFactory
{
    /// <summary>A recorded acceptance closes its document, version, hash and language in CHECKs (0215).</summary>
    private static readonly Dictionary<string, string> AcceptanceValues = new(StringComparer.Ordinal)
    {
        ["document"] = "terms",
        ["version"] = "2026-01",
        ["sha256"] = new('a', 64),
        ["language"] = "vi",
    };

    // References a CHECK demands of the generated row despite the nullable columns: the custom profile version and the
    // saved settings row of a pin (0145, 0163), the environment revision of a component that has a digest (0176), and the
    // source of a tracker filing (0183): exactly one of a manual result or one attempt, so the attempt replaces the result
    // when the test case key (which only an attempt may carry) is the key under test.
    private static bool IsRequiredByCheck(string table, string foreignKey, string? corruptedForeignKey) =>
        (table, foreignKey) is ("public.role_profile_use", "role_profile_use_version_fk")
            or ("public.ai_settings_use", "ai_settings_use_saved_fk")
            or ("public.release_component", "release_component_environment_revision_fk")
            or ("public.incident_label", "incident_label_created_by_fk")
            // An agent job (the default executor) must name its pool although the column is nullable (0204).
            or ("public.job", "job_pool_fk")
            // An agent job's lease names its service identity although a hosted lease leaves the column null (0209).
            or ("public.job_lease", "job_lease_identity_fk")
            // A candidate id requires its incident (0054 CHECK), and the corrupt row's own-org incident must already
            // exist when the candidate moves, so every generated call names one.
            or ("public.healing_llm_call", "healing_llm_call_incident_fk")
            // The operator shape of an assignment names its support grant (0215 made the column nullable for a
            // sign-up row); the operator shape keeps the composite grant key under test.
            or ("public.usage_plan_assignment", "usage_plan_assignment_grant_fk")
        || (table, foreignKey, corruptedForeignKey) is
            ("public.tracker_issue_operation", "tracker_issue_operation_attempt_fk", "tracker_issue_operation_test_case_fk")
        || (string.Equals(table, "public.tracker_issue_operation", StringComparison.Ordinal)
            && string.Equals(foreignKey, "tracker_issue_operation_manual_result_fk", StringComparison.Ordinal)
            && corruptedForeignKey is not ("tracker_issue_operation_attempt_fk" or "tracker_issue_operation_test_case_fk"));

    // Nullable columns a CHECK still demands of the generated row: notification.recipient_email while the row is open
    // (0166), an unbound script step's reason (0174), release_component.digest, which a row without a build label must
    // have (0176), and project_testability_snapshot.score, which a row without unavailable_reason must have (0187).
    private static bool IsRequiredColumnByCheck(string table, string column) =>
        (table, column) is ("public.notification", "recipient_email")
            or ("public.generated_script_step", "reason")
            or ("public.release_component", "digest")
            or ("public.project_testability_snapshot", "score")
            or ("public.generated_script_run", "reason")
            // The operator shape of an assignment names its operator too (0215 CHECK; the column is nullable since).
            or ("public.usage_plan_assignment", "operator_id");

    /// <summary>
    /// A corrupt row of the composite-FK suite fills <c>call_id</c>; the column that travels with it is set here, or a
    /// CHECK (23514) would answer before the foreign key (23503) under test.
    /// </summary>
    private static void ApplyAiCreditRules(string table, Dictionary<string, object> values)
    {
        if (!values.ContainsKey("call_id"))
        {
            return;
        }

        // A credit entry that names a call must be a call-bound kind (0135).
        if (string.Equals(table, "public.ai_credit_entry", StringComparison.Ordinal))
        {
            values["kind"] = "reserve";
        }

        // A transfer record is resolved with its call or not at all.
        if (string.Equals(table, "public.ai_transfer_intent", StringComparison.Ordinal))
        {
            values["resolved_at"] = DateTimeOffset.UtcNow;
        }
    }

    // A call that names an incident or candidate is not an authoring generation (0054 CHECK); the CHECK (23514)
    // would otherwise answer before the foreign key (23503) under test.
    private static void ApplyHealingCallRules(string table, Dictionary<string, object> values)
    {
        if (string.Equals(table, "public.healing_llm_call", StringComparison.Ordinal) && values.ContainsKey("incident_id"))
        {
            values["purpose"] = "candidate_generation";
        }
    }

    // An incident is unique per run and execution key, and takes both from its attempt, so a second incident of one
    // org needs a run, planned execution and attempt of its own.
    private async Task<GeneratedRow> CreateIncidentOfAnotherRunAsync(Guid org, CancellationToken cancellationToken)
    {
        (string Table, Guid Org)[] lineage =
            [("public.run", org), ("public.planned_execution", org), ("public.case_attempt", org)];
        var cached = lineage.Where(_created.ContainsKey).Select(key => (Key: key, Row: _created[key])).ToArray();
        foreach (var key in lineage)
        {
            _created.Remove(key);
        }

        try
        {
            return await CreateBesideCacheAsync("public.incident", org, cancellationToken);
        }
        finally
        {
            foreach (var key in lineage)
            {
                _created.Remove(key);
            }

            foreach (var (key, row) in cached)
            {
                _created[key] = row;
            }
        }
    }

    // The pin tables hold one row per run (0145, 0163): a corrupt row whose run key is not the key under test needs a
    // run of its own, or it duplicates the valid row's (org_id, ai_run_id) key (23505) before its foreign key is
    // reached.
    private async Task GivePinItsOwnRunAsync(
        string table,
        Guid org,
        string? corruptedForeignKey,
        Dictionary<string, object> values,
        CancellationToken cancellationToken)
    {
        // One current label per incident is a partial index, which the duplicate repair cannot see: the corrupt author
        // row takes an incident of its own, or it answers 23505 before its foreign key.
        if (string.Equals(corruptedForeignKey, "incident_label_created_by_fk", StringComparison.Ordinal))
        {
            var sibling = await CreateIncidentOfAnotherRunAsync(org, cancellationToken);
            values["incident_id"] = sibling.Values[TenantFkScan.TenantKeyColumn];
            return;
        }

        // A write consent names its connection (0183 CHECK ties the intent to it), so the connection key under test
        // needs the write intent, or the CHECK answers before the foreign key.
        if (string.Equals(table, "public.tracker_oauth_state", StringComparison.Ordinal)
            && string.Equals(corruptedForeignKey, "tracker_oauth_state_connection_fk", StringComparison.Ordinal))
        {
            values["intent"] = "write";
            return;
        }

        // The one-filing-per-source index is partial, so the duplicate repair cannot see it: every manual-source row
        // takes a result of its own, or a sibling on the same connection would answer 23505 before any key under test.
        if (string.Equals(table, "public.tracker_issue_operation", StringComparison.Ordinal))
        {
            // An attempt-sourced corrupt row (the test case key) reads the org's attempt, so a valid row creates one.
            if (corruptedForeignKey is null)
            {
                await ResolveParentAsync("public.case_attempt", org, null, createMissingParents: true, cancellationToken);
            }

            if (corruptedForeignKey is not ("tracker_issue_operation_manual_result_fk"
                or "tracker_issue_operation_attempt_fk" or "tracker_issue_operation_test_case_fk"))
            {
                var ownResult = await CreateBesideCacheAsync("public.manual_result", org, cancellationToken);
                values["manual_result_id"] = ownResult.Values[TenantFkScan.TenantKeyColumn];
            }

            return;
        }
        // A script pin is unique per run and script (0191) and a hosted request per run: each takes a run of its own,
        // and every valid pending marker a pin of its own, or a second row answers 23505 before any key under test.
        if (table is "public.script_run_pin" or "public.hosted_run_request")
        {
            if (corruptedForeignKey is not ("script_run_pin_run_fk" or "hosted_run_request_run_fk"))
            {
                var pinRun = await CreateBesideCacheAsync("public.run", org, cancellationToken);
                values["run_id"] = pinRun.Values[TenantFkScan.TenantKeyColumn];
            }

            return;
        }

        if (string.Equals(table, "public.script_run_pending", StringComparison.Ordinal))
        {
            if (corruptedForeignKey is null)
            {
                var pin = await CreateBesideCacheAsync("public.script_run_pin", org, cancellationToken);
                values["project_id"] = pin.Values["project_id"];
                values["run_id"] = pin.Values["run_id"];
                values["script_id"] = pin.Values["script_id"];
            }

            return;
        }

        if (string.Equals(table, "public.manual_run_case", StringComparison.Ordinal))
        {
            await GiveManualRunCaseItsVersionAsync(org, corruptedForeignKey, values, cancellationToken);
            return;
        }

        // A revision names a release and its component hash together (0176 CHECK), and holds one row per run: the
        // corrupt release reference needs both, or it fails before the foreign key under test is reached.
        if (string.Equals(corruptedForeignKey, "manual_evidence_revision_release_fk", StringComparison.Ordinal))
        {
            values["release_components_hash"] = $"sha256:{new string('a', 64)}";
            var run = await CreateBesideCacheAsync("public.manual_run", org, cancellationToken);
            values["manual_run_id"] = run.Values[TenantFkScan.TenantKeyColumn];
            return;
        }

        if (table is not ("public.role_profile_use" or "public.ai_settings_use")
            || corruptedForeignKey is null or "role_profile_use_run_fk" or "ai_settings_use_run_fk")
        {
            return;
        }

        var ownRun = await CreateBesideCacheAsync("public.authoring_generation", org, cancellationToken);
        values["ai_run_id"] = ownRun.Values[TenantFkScan.TenantKeyColumn];
    }
}
