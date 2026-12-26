namespace Isolation.Tests;

/// <summary>
/// A pinned manual run case (0172) names a version of its own case through the composite key
/// (org_id, project_id, manual_test_case_id, authoring_version_id), and its unique keys hold one
/// case per run. The factory mints the version row and gives every generated case its own case
/// and position, so the valid row and a corrupt sibling never collide on a unique key first.
/// </summary>
internal sealed partial class TenantRowFactory
{
    // A fresh position per generated case: manual_run_case_position_key is unique per run.
    private int _manualRunCasePosition;

    /// <summary>
    /// <c>manual_result_artifact</c> (0179) takes only a ready file of the row's own run case: its BEFORE trigger
    /// compares the artifact's project, run case, state and checksum. The row's generated artifact parent is a generic
    /// pending run artifact, so the hook writes one ready manual file of the row's run case and the row names it.
    /// </summary>
    private async Task GiveManualResultArtifactItsFileAsync(
        Guid org,
        string table,
        string? corruptedForeignKey,
        Dictionary<string, object> values)
    {
        if (!string.Equals(table, "public.manual_result_artifact", StringComparison.Ordinal))
        {
            return;
        }

        var sha256 = "sha256:" + new string('e', 64);
        values["sha256"] = sha256;
        var project = (Guid)values["project_id"];
        var runCase = (Guid)values["manual_run_case_id"];
        var run = (Guid)values["manual_run_id"];

        // The corrupted run-case key names another org's run; the artifact must still belong to the row's own org's
        // run case, whose run is the cached parent row's.
        if (corruptedForeignKey is "manual_result_artifact_run_case_fk" or "manual_result_artifact_result_fk"
            && _created.TryGetValue(("public.manual_run_case", org), out var cachedCase)
            && cachedCase.Values.TryGetValue("id", out var cachedId) && cachedId is Guid id && id == runCase
            && cachedCase.Values.TryGetValue("manual_run_id", out var cachedRun) && cachedRun is Guid runId)
        {
            run = runId;
        }

        var artifactId = Guid.CreateVersion7();
        await _insert(
            """
            insert into public.artifact
                (id, org_id, project_id, manual_run_id, manual_run_case_id, kind, object_key, media_type, bytes,
                 checksum, sensitivity, scan_state, state, file_name)
            values (@id, @org_id, @project_id, @manual_run_id, @manual_run_case_id, 'screenshot',
                'org/' || @org_id::text || '/project/' || @project_id::text || '/input/' || @id::text,
                'image/png', 1, @checksum, 'normal', 'clean', 'ready', 'generated screenshot.png')
            """,
            [
                ("id", artifactId),
                ("org_id", org),
                ("project_id", project),
                ("manual_run_id", run),
                ("manual_run_case_id", runCase),
                ("checksum", sha256),
            ]).ConfigureAwait(false);
        values["artifact_id"] = artifactId;
    }

    /// <summary>
    /// A manual result file (0179) has no run or attempt and an input-form key; the run-bound shape a generated
    /// artifact has would be refused by artifact_run_scope_check before the run case key is asked.
    /// </summary>
    private static void ApplyRunlessArtifactShape(
        string table,
        string? corruptedForeignKey,
        Dictionary<string, object> values)
    {
        if (!string.Equals(table, "public.artifact", StringComparison.Ordinal)
            || corruptedForeignKey is not ("artifact_manual_run_case_fk" or "artifact_generated_script_fk"))
        {
            return;
        }

        values.Remove("run_id");
        values.Remove("execution_key");
        values.Remove("attempt_no");
        values["kind"] = "screenshot";
        var prefix = $"org/{values[TenantFkScan.TenantColumn]}/project/{values["project_id"]}";
        if (string.Equals(corruptedForeignKey, "artifact_manual_run_case_fk", StringComparison.Ordinal))
        {
            values["object_key"] = $"{prefix}/input/{values[TenantFkScan.TenantKeyColumn]}";
            return;
        }

        // A script file is sensitive, names its steps and embeds its script in the key (artifact_script_owner_check).
        values["sensitivity"] = "sensitive";
        values["script_step_nos"] = new short[] { 1 };
        values["object_key"] =
            $"{prefix}/script/{values["generated_script_id"]}/{values[TenantFkScan.TenantKeyColumn]}";
    }

    private async Task GiveManualRunCaseItsVersionAsync(
        Guid org,
        string? corruptedForeignKey,
        Dictionary<string, object> values,
        CancellationToken cancellationToken)
    {
        // A case-key corruption must keep the other org's case id so the case FK is the one that refuses.
        Guid caseId;
        if (string.Equals(corruptedForeignKey, "manual_run_case_case_fk", StringComparison.Ordinal))
        {
            caseId = (Guid)values["manual_test_case_id"];
        }
        else
        {
            var ownCase = await CreateBesideCacheAsync("public.manual_test_case", org, cancellationToken);
            caseId = (Guid)ownCase.Values[TenantFkScan.TenantKeyColumn];
            values["manual_test_case_id"] = caseId;
        }

        values["position"] = Interlocked.Increment(ref _manualRunCasePosition);

        // A version-key corruption must leave the version dangling so the version FK is the one that refuses.
        if (string.Equals(corruptedForeignKey, "manual_run_case_version_fk", StringComparison.Ordinal))
        {
            values["authoring_version_id"] = Guid.CreateVersion7();
            return;
        }

        var template = await CreateAsync("public.authoring_version", org, cancellationToken);
        var pinnedValues = new Dictionary<string, object>(template.Values, StringComparer.Ordinal)
        {
            ["id"] = Guid.CreateVersion7(),
            ["project_id"] = values["project_id"],
            ["entity_kind"] = "manual_test_case",
            ["entity_id"] = caseId,
            ["version_no"] = 1,
        };
        var pinned = GeneratedRow.Build(_schema, "public.authoring_version", pinnedValues);
        await _insert(pinned.InsertSql, pinned.Parameters);
        values["authoring_version_id"] = pinned.Values["id"];
    }
}
