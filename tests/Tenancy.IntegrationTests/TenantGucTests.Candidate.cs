namespace Tenancy.IntegrationTests;

public sealed partial class TenantGucTests
{
    // Migration 0207: one proposed candidate on the seeded incident, approved revision and artifact, so the
    // fail-closed-zero read has a row of the table to hide.
    private static async Task SeedCandidateAsync(TenantScope scope, Guid orgId, Guid projectId, Guid incidentId, Guid artifactId) =>
        await scope.ExecuteAsync(
            """
            insert into public.healing_candidate
                (id, org_id, project_id, incident_id, strategy, candidate_hash, base_script_revision, base_content_hash,
                 context_hash, rule_version, step_no, old_locator, new_locator, patch_artifact_id, uniqueness, confidence,
                 expires_at)
            select @id, r.org_id, r.project_id, @incident_id, 'role', @hash, r.id, r.content_hash, @hash,
                   'locator-rules-v1', 1, '{}'::jsonb, '{}'::jsonb, @artifact_id, 'proven', 0.5, now() + interval '1 day'
              from public.script_revision r
             where r.org_id = @org_id and r.project_id = @project_id
             limit 1
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("incident_id", incidentId),
            ("artifact_id", artifactId),
            ("hash", "sha256:" + new string('c', 64)));
}
