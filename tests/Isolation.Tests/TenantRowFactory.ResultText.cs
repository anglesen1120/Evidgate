namespace Isolation.Tests;

internal sealed partial class TenantRowFactory
{
    private const string ResultRunKind = "release_summary";

    // Set only while the run of a result text is being generated: its action and output kind never change later.
    private bool _resultTextRun;

    // A result text is stored only while a run of its own kind is running, so the valid row takes a run of its own and
    // starts it. A corrupt row keeps the other org's cached run, which the row guard refuses.
    private async Task GiveResultTextItsRunAsync(Guid org, Dictionary<string, object> values, CancellationToken cancellationToken)
    {
        GeneratedRow run;
        _resultTextRun = true;
        try
        {
            run = await CreateBesideCacheAsync("public.authoring_generation", org, cancellationToken);
        }
        finally
        {
            _resultTextRun = false;
        }

        var id = run.Values[TenantFkScan.TenantKeyColumn];
        await _insert(
            "update public.authoring_generation set state = 'running', started_at = now() where id = @id",
            [("id", id)]);
        values["project_id"] = run.Values["project_id"];
        values[TenantFkScan.TenantKeyColumn] = id;
    }

    private void ApplyResultTextRunKind(string table, Dictionary<string, object> values)
    {
        if (_resultTextRun && string.Equals(table, "public.authoring_generation", StringComparison.Ordinal))
        {
            values["action"] = ResultRunKind;
            values["output_kind"] = ResultRunKind;
        }
    }
}
