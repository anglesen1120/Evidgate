namespace Tenancy.IntegrationTests;

public sealed partial class TenantGucTests
{
    // Migration 0204: one declared origin and one request naming the seeded run and approved revision.
    private static async Task SeedHostedRunAsync(TenantScope scope, Guid orgId, Guid projectId, Guid runId)
    {
        var originId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.hosted_egress_origin (id, org_id, project_id, host, port)
            values (@id, @org_id, @project_id, 'shop.example.test', 443)
            """,
            ("id", originId),
            ("org_id", orgId),
            ("project_id", projectId));
        await scope.ExecuteAsync(
            """
            insert into public.hosted_run_request
                (id, org_id, project_id, run_id, script_revision_id, script_id, content_hash, origin_id)
            select @id, sr.org_id, sr.project_id, @run_id, sr.id, sr.script_id, sr.content_hash, @origin_id
              from public.script_revision sr
             where sr.org_id = @org_id and sr.project_id = @project_id
             limit 1
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("run_id", runId),
            ("origin_id", originId));
    }
}
