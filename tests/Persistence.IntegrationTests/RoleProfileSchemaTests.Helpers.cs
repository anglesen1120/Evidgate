using System.Globalization;
using Npgsql;
using Shouldly;

namespace Persistence.IntegrationTests;

/// <summary>Row writers and catalogue probes of the role profile schema tests.</summary>
public sealed partial class RoleProfileSchemaTests
{
    private static async Task<Guid> InsertUseAsync(
        NpgsqlConnection connection, Guid org, Guid project, Guid profile, int versionNo) =>
        await ScalarAsync<Guid>(
            connection,
            """
            insert into public.role_profile_use
                (id, org_id, project_id, ai_run_id, profile_id, version_no, content_hash, source,
                 custom_profile_id, run_note_hash)
            values (@id, @org_id, @project_id, @ai_run_id, @profile_id, @version_no, @content_hash, 'custom',
                    @profile_id, @run_note_hash)
            returning id
            """,
            ("id", Guid.CreateVersion7()), ("org_id", org), ("project_id", project),
            ("ai_run_id", await InsertGenerationAsync(connection, org, project)),
            ("profile_id", profile), ("version_no", versionNo),
            ("content_hash", Hash('a')), ("run_note_hash", Hash('f')));

    /// <summary>A queued generation of the project, the run a pin row must name (0148, 0163).</summary>
    private static async Task<Guid> InsertGenerationAsync(NpgsqlConnection connection, Guid org, Guid project)
    {
        var id = Guid.CreateVersion7();
        var hash = Hash('a');
        await ExecuteAsync(
            connection,
            """
            insert into public.authoring_generation
                (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
                 output_kind, output_schema_version, prompt_version, model_tier, model, input_hash, cache_key,
                 idempotency_key, request_hash)
            values (@id, @org_id, @project_id, 'checklist', '[]'::jsonb, '{}'::jsonb, '{}'::jsonb, '{}'::jsonb,
                    'checklist', 'v1', 'v1', 'small', 'model-a', @hash, @hash, @idempotency_key, @hash)
            """,
            ("id", id), ("org_id", org), ("project_id", project), ("hash", hash),
            ("idempotency_key", "probe-" + id.ToString("N", CultureInfo.InvariantCulture)));
        return id;
    }

    private static async Task<PostgresException> InsertUseErrorAsync(
        NpgsqlConnection connection, Guid org, Guid project, Guid profile, int versionNo) =>
        await Should.ThrowAsync<PostgresException>(() =>
            InsertUseAsync(connection, org, project, profile, versionNo));

    private static async Task<long> CountUseAsync(NpgsqlConnection connection, Guid useId) =>
        await ScalarAsync<long>(connection, "select count(*) from public.role_profile_use where id = @id", ("id", useId));

    private static async Task<long> CountProfileAsync(NpgsqlConnection connection, Guid profileId) =>
        await ScalarAsync<long>(connection, "select count(*) from public.role_profile where id = @id", ("id", profileId));

    private static async Task<bool> HasPrivilegeAsync(NpgsqlConnection connection, string role, string table, string privilege) =>
        await ScalarAsync<bool>(
            connection,
            "select has_table_privilege(@role, @table, @privilege)",
            ("role", role), ("table", table), ("privilege", privilege));

    private static string Hash(char fill) => "sha256:" + new string(fill, 64);

    private static string Slug(string prefix) =>
        $"{prefix}-{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12]}";

    private static async Task<int> ExecuteAsync(
        NpgsqlConnection connection, string sql, params (string Name, object Value)[] values) =>
        await ExecuteAsync(connection, transaction: null, sql, values);

    private static async Task<int> ExecuteAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, params (string Name, object Value)[] values)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync(Token);
    }

    private static async Task<T> ScalarAsync<T>(
        NpgsqlConnection connection, string sql, params (string Name, object Value)[] values) =>
        await ScalarAsync<T>(connection, transaction: null, sql, values);

    private static async Task<T> ScalarAsync<T>(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, params (string Name, object Value)[] values)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(Token))!;
    }
}
