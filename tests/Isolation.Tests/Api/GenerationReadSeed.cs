using Npgsql;

namespace Isolation.Tests.Api;

internal static class GenerationReadSeed
{
    // The generation routes need a row the owner inserts: this isolation host configures no provider, credit or
    // routing, so a create probe never reaches a queued row. Two queued rows per project: one is the object the read
    // and cancel probes name, and the second gives the list walk a next_cursor to follow.
    internal static async Task<Guid> SeedAsync(string connectionString, Guid org, Guid project, Guid intake, CancellationToken token)
    {
        var id = await InsertAsync(connectionString, org, project, intake, token);
        await InsertAsync(connectionString, org, project, intake, token);
        return id;
    }

    private static async Task<Guid> InsertAsync(string connectionString, Guid org, Guid project, Guid intake, CancellationToken token)
    {
        var id = Guid.CreateVersion7();
        var hash = "sha256:" + new string('c', 64);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(token);
        const string sql = """
            insert into public.authoring_generation
                (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
                 output_kind, output_schema_version, prompt_version, model_tier, model, input_hash, cache_key,
                 idempotency_key, request_hash)
            values (@id, @org, @project, 'checklist', jsonb_build_array(@intake::text),
                jsonb_build_object('feature_node_id', @intake::text, 'intake_id', @intake::text, 'text_hash', @hash),
                jsonb_build_object('id', @id::text, 'version_no', 1, 'content_hash', @hash, 'source', 'saved'),
                jsonb_build_object('id', @id::text, 'version_no', 1, 'content_hash', @hash, 'source', 'custom'),
                'checklist', 'checklist.v1', 'v1', 'small', 'small-model', @hash, @hash,
                @key, @hash)
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("org", org);
        command.Parameters.AddWithValue("project", project);
        command.Parameters.AddWithValue("intake", intake);
        command.Parameters.AddWithValue("hash", hash);
        command.Parameters.AddWithValue("key", "isolation-generation-" + id.ToString("N"));
        await command.ExecuteNonQueryAsync(token);
        return id;
    }
}
