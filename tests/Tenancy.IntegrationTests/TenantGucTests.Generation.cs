namespace Tenancy.IntegrationTests;

public sealed partial class TenantGucTests
{
    /// <summary>
    /// One queued authoring generation (migration 0148), its settings pin (0163) and one stored answer it produced
    /// (0156), written as the owner so the fail-closed-zero and own-tenant-only reads have a row in each table to hide
    /// or show.
    /// </summary>
    private static async Task<Guid> SeedGenerationAsync(TenantScope scope, Guid orgId, Guid projectId)
    {
        var hash = "sha256:" + new string('a', 64);
        var generationId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.authoring_generation
                (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
                 output_kind, output_schema_version, prompt_version, model_tier, model, input_hash, cache_key,
                 idempotency_key, request_hash)
            values (@id, @org_id, @project_id, 'checklist', '[]'::jsonb, '{}'::jsonb, '{}'::jsonb, '{}'::jsonb,
                    'checklist', 'v1', 'v1', 'small', 'model-a', @hash, @hash, 'probe', @hash)
            """,
            ("id", generationId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("hash", hash));
        await scope.ExecuteAsync(
            """
            insert into public.authoring_generation_cache
                (id, org_id, project_id, cache_key, action, output_kind, output_schema_version, prompt_version, model,
                 input_hash, ai_settings_content_hash, role_profile_content_hash, run_note_hash, output, output_hash,
                 producer_generation_id)
            values (@id, @org_id, @project_id, @hash, 'checklist', 'checklist', 'v1', 'v1', 'model-a',
                    @hash, @hash, @hash, @hash, '{}'::jsonb, @hash, @generation_id)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("hash", hash),
            ("generation_id", generationId));
        await scope.ExecuteAsync(
            """
            insert into public.ai_settings_use
                (id, org_id, project_id, ai_run_id, source, settings_id, version_no, content_hash,
                 template_code, template_version)
            values (@id, @org_id, @project_id, @ai_run_id, 'default_template', null, 0, @hash, 'default', 1)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("ai_run_id", generationId),
            ("hash", hash));
        await SeedResultTextAsync(scope, orgId, projectId, hash);
        return generationId;
    }

    /// <summary>One stored result text (0213), which the row guard accepts only while its run of that kind runs.</summary>
    private static async Task SeedResultTextAsync(TenantScope scope, Guid orgId, Guid projectId, string hash)
    {
        var id = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.authoring_generation
                (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
                 output_kind, output_schema_version, prompt_version, model_tier, model, input_hash, cache_key,
                 idempotency_key, request_hash)
            values (@id, @org_id, @project_id, 'release_summary', '[]'::jsonb, '{}'::jsonb, '{}'::jsonb, '{}'::jsonb,
                    'release_summary', 'v1', 'v1', 'small', 'model-a', @hash, @hash, 'probe-result', @hash)
            """,
            ("id", id),
            ("org_id", orgId),
            ("project_id", projectId),
            ("hash", hash));
        await scope.ExecuteAsync(
            "update public.authoring_generation set state = 'running', started_at = now() where id = @id",
            ("id", id));
        await scope.ExecuteAsync(
            """
            insert into public.authoring_result_text (id, org_id, project_id, output_kind, statements, facts)
            values (@id, @org_id, @project_id, 'release_summary', '[{}]'::jsonb, '{}'::jsonb)
            """,
            ("id", id),
            ("org_id", orgId),
            ("project_id", projectId));
    }
}
