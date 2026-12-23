namespace Isolation.Tests;

internal sealed partial class TenantRowFactory
{
    // The exclusive CHECKs (0145, 0163) make the custom profile version and the saved settings row the generated
    // shape of a pin, despite the nullable columns.
    private static bool IsRequiredPinReference(string table, string foreignKey) =>
        (table, foreignKey) is ("public.role_profile_use", "role_profile_use_version_fk")
            or ("public.ai_settings_use", "ai_settings_use_saved_fk");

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

        if (table is not ("public.role_profile_use" or "public.ai_settings_use")
            || corruptedForeignKey is null or "role_profile_use_run_fk" or "ai_settings_use_run_fk")
        {
            return;
        }

        var ownRun = await CreateBesideCacheAsync("public.authoring_generation", org, cancellationToken);
        values["ai_run_id"] = ownRun.Values[TenantFkScan.TenantKeyColumn];
    }
}
