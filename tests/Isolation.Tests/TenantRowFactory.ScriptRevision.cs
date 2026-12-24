namespace Isolation.Tests;

/// <summary>
/// The revision guard requires a <c>script_revision</c> row's text, hash, case, case version, catalogue case and lint
/// state to equal its script's; the row copies them from the script it names, so only the approval foreign key reaches
/// the foreign-key error this matrix asserts. The script and case keys are excluded there.
/// </summary>
internal sealed partial class TenantRowFactory
{
    private void CopyScriptRevisionFields(string table, Guid org, GeneratedRow? sibling, Dictionary<string, object> values)
    {
        if (!string.Equals(table, "public.script_revision", StringComparison.Ordinal)
            || !values.TryGetValue("script_id", out var raw)
            || raw is not Guid scriptId)
        {
            return;
        }

        GeneratedRow? script = null;
        if (sibling is not null && Equals(sibling.Values[TenantFkScan.TenantKeyColumn], scriptId))
        {
            script = sibling;
        }
        else if (_created.TryGetValue(("public.generated_script", org), out var cached)
            && Equals(cached.Values[TenantFkScan.TenantKeyColumn], scriptId))
        {
            script = cached;
        }

        if (script is null)
        {
            throw new InvalidOperationException("script_revision requires a generated_script parent row of its org");
        }

        foreach (var column in new[] { "content", "content_hash", "manual_test_case_id", "manual_case_version_no", "lint_state" })
        {
            values[column] = script.Values[column];
        }

        if (script.Values.TryGetValue("test_case_id", out var testCase) && testCase is not null)
        {
            values["test_case_id"] = testCase;
        }
        else
        {
            values.Remove("test_case_id");
        }
    }
}
