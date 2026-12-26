namespace Hosts.IntegrationTests.SecretCanary;

internal sealed partial class CanaryWorld
{
    /// <summary>One stored report in the admin's project, the thing a share link points at.</summary>
    internal async Task<Guid> SeedReportAsync(CanaryActor admin)
    {
        var id = Guid.CreateVersion7();
        const string payload = """{"schema_version":1,"language":"en","sections":[{"id":"test_cases","data":{"title":"Test cases","labels":{},"groups":[]}}]}""";
        await ExecuteAsync(
            "insert into public.test_report (id, org_id, project_id, job_id, scope_kind, selected_ids, sections, language, schema_version, pinned_versions, payload, content_hash) "
            + "values (@id, @org, @project, @job, 'requirements', jsonb_build_array(@requirement::text), '[\"test_cases\"]'::jsonb, 'en', 1, '{}'::jsonb, @payload::jsonb, 'sha256:' || repeat('a', 64))",
            ("id", id), ("org", admin.OrgId!.Value), ("project", admin.ProjectId!.Value), ("job", Guid.CreateVersion7()),
            ("requirement", Guid.CreateVersion7().ToString("D")), ("payload", payload));

        return id;
    }
}
