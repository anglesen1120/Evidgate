namespace Tenancy.IntegrationTests;

public sealed partial class TenantGucTests
{
    /// <summary>
    /// One queued authoring generation (migration 0148), written as the owner so the fail-closed-zero and
    /// own-tenant-only reads have a row in the table to hide or show.
    /// </summary>
    private static async Task SeedGenerationAsync(TenantScope scope, Guid orgId, Guid projectId)
    {
        var hash = "sha256:" + new string('a', 64);
        await scope.ExecuteAsync(
            """
            insert into public.authoring_generation
                (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
                 output_kind, output_schema_version, prompt_version, model_tier, model, input_hash, cache_key,
                 idempotency_key, request_hash)
            values (@id, @org_id, @project_id, 'checklist', '[]'::jsonb, '{}'::jsonb, '{}'::jsonb, '{}'::jsonb,
                    'checklist', 'v1', 'v1', 'small', 'model-a', @hash, @hash, 'probe', @hash)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("hash", hash));
    }
}
