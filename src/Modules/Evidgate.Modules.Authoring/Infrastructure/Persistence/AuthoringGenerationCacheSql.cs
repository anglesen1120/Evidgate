namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>The statements of the generation cache. Every one names the organization and the project.</summary>
internal static class AuthoringGenerationCacheSql
{
    /// <summary>The stored answer of one key.</summary>
    internal const string Find = """
        select c.output::text as Output, c.output_hash as OutputHash, c.output_schema_version as OutputSchemaVersion
          from public.authoring_generation_cache c
         where c.org_id = @org_id
           and c.project_id = @project_id
           and c.cache_key = @cache_key
        """;

    /// <summary>
    /// Stores one answer. Of two runs that finish the same request together, the first keeps the row and the second
    /// writes nothing.
    /// </summary>
    internal const string Insert = """
        insert into public.authoring_generation_cache (
            id, org_id, project_id, cache_key, action, output_kind, output_schema_version, prompt_version, model,
            input_hash, ai_settings_content_hash, role_profile_content_hash, run_note_hash, output, output_hash,
            producer_generation_id)
        values (
            @id, @org_id, @project_id, @cache_key, @action, @output_kind, @output_schema_version, @prompt_version,
            @model, @input_hash, @ai_settings_content_hash, @role_profile_content_hash, @run_note_hash,
            cast(@output as jsonb), @output_hash, @producer_generation_id)
        on conflict (org_id, project_id, cache_key) do nothing
        """;

    /// <summary>Counts one run served from the stored answer.</summary>
    internal const string CountHit = """
        update public.authoring_generation_cache
           set hits = hits + 1, last_hit_at = @now
         where org_id = @org_id
           and project_id = @project_id
           and cache_key = @cache_key
        """;

    /// <summary>One stored answer as the lookup reads it.</summary>
    internal sealed class StoredRow
    {
        /// <summary>The answer as JSON text.</summary>
        public string Output { get; init; } = string.Empty;

        /// <summary>The canonical digest of the answer.</summary>
        public string OutputHash { get; init; } = string.Empty;

        /// <summary>The schema the answer satisfied when it was stored.</summary>
        public string OutputSchemaVersion { get; init; } = string.Empty;
    }
}
