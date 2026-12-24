namespace Isolation.Tests;

internal sealed partial class TenantRowFactory
{
    // References a CHECK demands of the generated row despite the nullable columns: the custom profile version and the
    // saved settings row of a pin (0145, 0163), and the environment revision of a component that has a digest (0176).
    private static bool IsRequiredByCheck(string table, string foreignKey) =>
        (table, foreignKey) is ("public.role_profile_use", "role_profile_use_version_fk")
            or ("public.ai_settings_use", "ai_settings_use_saved_fk")
            or ("public.release_component", "release_component_environment_revision_fk");

    // Nullable columns a CHECK still demands of the generated row: notification.recipient_email while the row is open
    // (0166), an unbound script step's reason (0174), release_component.digest, which a row without a build label must
    // have (0176), and project_testability_snapshot.score, which a row without unavailable_reason must have (0187).
    private static bool IsRequiredColumnByCheck(string table, string column) =>
        (table, column) is ("public.notification", "recipient_email")
            or ("public.generated_script_step", "reason")
            or ("public.release_component", "digest")
            or ("public.project_testability_snapshot", "score");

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
