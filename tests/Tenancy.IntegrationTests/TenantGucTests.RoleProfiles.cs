namespace Tenancy.IntegrationTests;

public sealed partial class TenantGucTests
{
    /// <summary>
    /// One identity, its version and a pinned use row (migration 0145, pinned to the seeded generation by 0163),
    /// written as the owner so the fail-closed-zero and own-org-only reads have a row in each tenant table to hide
    /// or show.
    /// </summary>
    private static async Task SeedRoleProfilesAsync(
        TenantScope scope, Guid orgId, Guid projectId, Guid authorMembershipId, Guid aiRunId)
    {
        var profileId = Guid.CreateVersion7();
        var versionId = Guid.CreateVersion7();
        var contentHash = "sha256:" + new string('c', 64);
        await scope.ExecuteAsync(
            """
            insert into public.role_profile (id, org_id, project_id)
            values (@id, @org_id, @project_id)
            """,
            ("id", profileId),
            ("org_id", orgId),
            ("project_id", projectId));
        await scope.ExecuteAsync(
            """
            insert into public.role_profile_version
                (id, org_id, project_id, profile_id, version_no, content, content_hash, author_membership_id)
            values (@id, @org_id, @project_id, @profile_id, 1, '{}'::jsonb, @content_hash, @author_membership_id)
            """,
            ("id", versionId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("profile_id", profileId),
            ("content_hash", contentHash),
            ("author_membership_id", authorMembershipId));
        await scope.ExecuteAsync(
            """
            insert into public.role_profile_use
                (id, org_id, project_id, ai_run_id, profile_id, version_no, content_hash, source,
                 custom_profile_id, run_note_hash)
            values (@id, @org_id, @project_id, @ai_run_id, @profile_id, 1, @content_hash, 'custom',
                    @profile_id, @run_note_hash)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("ai_run_id", aiRunId),
            ("profile_id", profileId),
            ("content_hash", contentHash),
            ("run_note_hash", "sha256:" + new string('d', 64)));
    }
}
