using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Evidgate.Modules.Evidence.Domain;

namespace Tenancy.IntegrationTests;

/// <summary>What a seeded page file of a generated script looks like; every default is a clean, ready outline.</summary>
internal sealed record ScriptFileOptions
{
    public string State { get; init; } = ArtifactState.Ready;

    public string ScanState { get; init; } = ArtifactScanState.Clean;

    public string Kind { get; init; } = ArtifactKind.A11ySnapshot;

    public string MediaType { get; init; } = ScriptFileSeed.JsonType;

    /// <summary>The bytes the object holds and the row declares.</summary>
    public byte[] Body { get; init; } = "{\"role\":\"main\"}"u8.ToArray();

    /// <summary>Whether the bytes are really put in the bucket at the row's key.</summary>
    public bool StoreObject { get; init; } = true;

    public DateTimeOffset? CreatedAt { get; init; }

    public DateTimeOffset? UpdatedAt { get; init; }

    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>The row's <c>bytes</c> when it must differ from the body's length (a gigabyte for usage maths).</summary>
    public long? DeclaredBytes { get; init; }

    /// <summary>The steps the file was captured for, as a Postgres array literal.</summary>
    public string StepNos { get; init; } = "{1}";
}

/// <summary>SQL that seeds a generated script and the page files it owns, as the migration owner.</summary>
internal static class ScriptFileSeed
{
    internal const string JsonType = "application/json";

    internal const string PngType = "image/png";

    /// <summary>Steps every seeded script has: numbers 1 to 3.</summary>
    internal const int StepCount = 3;

    /// <summary>Seeds one generated script with its steps and answers its id.</summary>
    internal static async Task<Guid> SeedScriptAsync(
        PostgresTenancyFixture fixture, string database, Guid org, Guid project)
    {
        var script = Guid.CreateVersion7();
        await fixture.ExecuteAsync(database, ScriptSql(org, project, script));
        return script;
    }

    /// <summary>
    /// Seeds one page file of <paramref name="script"/>, writing its bytes first when
    /// <paramref name="store"/> is given and the options ask for the object.
    /// </summary>
    internal static async Task<Seeded> SeedFileAsync(
        PostgresTenancyFixture fixture,
        string database,
        SeaweedFsStore? store,
        Guid org,
        Guid project,
        Guid script,
        ScriptFileOptions? options = null)
    {
        options ??= new ScriptFileOptions();
        var id = Guid.CreateVersion7();
        var key = Key(org, project, script, id);
        if (store is not null && options.StoreObject)
        {
            await store.PutAsync(key, options.Body);
        }

        await fixture.ExecuteAsync(database, FileSql(org, project, script, id, options));
        return new Seeded(id, key);
    }

    /// <summary>A generated script of one project with three unbound steps, and the rows it hangs from.</summary>
    internal static string ScriptSql(Guid org, Guid project, Guid script)
    {
        var author = Guid.CreateVersion7();
        var node = Guid.CreateVersion7();
        var item = Guid.CreateVersion7();
        var manualCase = Guid.CreateVersion7();
        // The case code is unique per project and takes digits only after the dash.
        var code = string.Create(
            CultureInfo.InvariantCulture, $"SF-{BitConverter.ToUInt32(script.ToByteArray(), 12):D10}");
        var steps = new StringBuilder();
        for (var step = 1; step <= StepCount; step++)
        {
            steps.Append(CultureInfo.InvariantCulture, $"""
                insert into public.generated_script_step
                  (id, org_id, project_id, script_id, step_no, binding_state, binding_source, reason)
                values ('{Guid.CreateVersion7():D}', '{org:D}', '{project:D}', '{script:D}', {step}, 'unbound', 'none',
                        'no_candidate');

                """);
        }

        return $"""
            insert into public.membership (id, org_id, invited_email)
            values ('{author:D}', '{org:D}', 'author-{author:N}@example.test');
            insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position)
            values ('{node:D}', '{org:D}', '{project:D}', null, 'module', 'Node',
                    (select coalesce(max(position), -1) + 1 from public.feature_node
                      where org_id = '{org:D}' and project_id = '{project:D}' and parent_id is null));
            insert into public.checklist_item (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
            values ('{item:D}', '{org:D}', '{project:D}', '{node:D}', 'Item', 'high', 'active', 'manual', 0);
            insert into public.manual_test_case (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
            values ('{manualCase:D}', '{org:D}', '{project:D}', '{item:D}', '{code}', 'Case', jsonb_build_object(), 'high', 'approved', 'manual');
            insert into public.generated_script
              (id, org_id, project_id, manual_test_case_id, manual_case_version_no, environment_name, environment_url_hash,
               state, content, content_hash, lint_state, bound_count, unbound_count, not_applicable_count, created_by)
            values ('{script:D}', '{org:D}', '{project:D}', '{manualCase:D}', 1, 'staging', 'sha256:' || repeat('c', 64),
                    'draft', '// seeded script', 'sha256:' || repeat('c', 64), 'unavailable', 0, {StepCount}, 0, '{author:D}');
            {steps}
            """;
    }

    /// <summary>The final object key a script file of this row carries.</summary>
    internal static string Key(Guid org, Guid project, Guid script, Guid id) =>
        ArtifactKeyMinter.Script(org, project, script, id);

    /// <summary>The checksum the row carries unless a test pins one: sha256 of the artifact id's text.</summary>
    internal static string ChecksumOf(Guid id) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id.ToString("D"))));

    /// <summary>One script-owned <c>artifact</c> row: sensitive, no run, the script's own key, owned by a member credential.</summary>
    internal static string FileSql(Guid org, Guid project, Guid script, Guid id, ScriptFileOptions options)
    {
        var created = (options.CreatedAt ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var updated = (options.UpdatedAt ?? created).ToUniversalTime();
        var expires = options.ExpiresAt is { } at ? $"'{at.ToUniversalTime():O}'" : "null";
        var bytes = options.DeclaredBytes ?? options.Body.LongLength;
        return $"""
            insert into public.artifact
              (id, org_id, project_id, generated_script_id, script_step_nos, kind, object_key, media_type, checksum,
               sensitivity, scan_state, state, bytes, expires_at, owner_credential_id, created_at, updated_at)
            values ('{id:D}', '{org:D}', '{project:D}', '{script:D}', '{options.StepNos}'::smallint[], '{options.Kind}',
                    '{Key(org, project, script, id)}', '{options.MediaType}', '{ChecksumOf(id)}', 'sensitive',
                    '{options.ScanState}', '{options.State}', {bytes.ToString(CultureInfo.InvariantCulture)}, {expires},
                    'user:{Guid.CreateVersion7():D}', '{created:O}', '{updated:O}')
            """;
    }
}
