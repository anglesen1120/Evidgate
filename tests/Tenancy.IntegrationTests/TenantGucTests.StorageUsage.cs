namespace Tenancy.IntegrationTests;

public sealed partial class TenantGucTests
{
    /// <summary>
    /// One day's storage row (migration 0159), written as the owner so the fail-closed-zero and own-tenant-only reads
    /// have a row in the table to hide or show.
    /// </summary>
    private static async Task SeedStorageUsageAsync(TenantScope scope, Guid orgId, Guid projectId)
    {
        await scope.ExecuteAsync(
            """
            insert into public.storage_usage_daily
                (id, org_id, project_id, day, bytes_stored, objects, byte_seconds, gb_month, artifact_failures)
            values (@id, @org_id, @project_id, @day, 1000, 2, 86400000, 0.001, 0)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("day", new DateOnly(2026, 10, 1)));
    }
}
