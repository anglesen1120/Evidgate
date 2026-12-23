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
