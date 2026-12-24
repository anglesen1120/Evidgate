using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Application;

namespace Evidgate.Modules.Healing.Infrastructure.Persistence;

/// <summary><see cref="IIncidentContextStore"/> over the worker's tenant transaction.</summary>
internal sealed class IncidentContextStore(ITenantDb db, ITenantScopeAccessor scopes) : IIncidentContextStore
{
    // The tenant scope's org and the payload's project and run are the scope check; RLS hides other orgs.
    private const string Lock = """
        select id as "Id",
               attempt_id as "AttemptId",
               case_revision_id as "CaseRevisionId",
               execution_key as "ExecutionKey",
               content_hash as "ContentHash",
               case_id as "CaseId"
          from public.incident
         where org_id = @org_id
           and project_id = @project_id
           and run_id = @run_id
           and id = @incident_id
           for update
        """;

    // Every nullable member is cast so Npgsql can bind a null; the hash predicate makes a late writer a no-op.
    private const string Update = """
        update public.incident
           set error_text = @error_text::text,
               error_text_truncated = @error_text_truncated::boolean,
               error_class = @error_class::text,
               locator_strategy = @locator_strategy::text,
               old_locator = @old_locator::text,
               old_locator_name = @old_locator_name::text,
               locator_action = @locator_action::text,
               suite_revision_id = @suite_revision_id::uuid,
               environment_revision_id = @environment_revision_id::uuid,
               dom_artifact_id = @dom_artifact_id::uuid,
               a11y_artifact_id = @a11y_artifact_id::uuid,
               trace_artifact_id = @trace_artifact_id::uuid,
               content_hash = @content_hash::text,
               redaction_report_hash = @redaction_report_hash::text,
               context_missing = @context_missing::jsonb,
               fingerprint = @fingerprint::text,
               fingerprint_version = @fingerprint_version::text
         where org_id = @org_id
           and id = @incident_id
           and content_hash is null
        """;

    internal const string LockUnfingerprinted = """
        select id as "Id",
               case_id as "CaseId",
               error_class as "ErrorClass",
               locator_strategy as "LocatorStrategy",
               old_locator as "OldLocator",
               old_locator_name as "OldLocatorName",
               locator_action as "LocatorAction",
               error_text as "ErrorText"
          from public.incident
         where org_id = @org_id
           and content_hash is not null
           and fingerprint_version is null
         order by id
         limit @limit
           for update skip locked
        """;

    private const string UpdateFingerprints = """
        update public.incident as i
           set fingerprint = f.fingerprint,
               fingerprint_version = f.version
          from jsonb_to_recordset(@rows::jsonb) as f(id uuid, fingerprint text, version text)
         where i.org_id = @org_id
           and i.id = f.id
           and i.fingerprint_version is null
        """;

    /// <inheritdoc />
    public Task<IReadOnlyList<IncidentUnfingerprinted>> LockUnfingerprintedAsync(
        int limit, CancellationToken cancellationToken) =>
        db.QueryAsync<IncidentUnfingerprinted>(
            LockUnfingerprinted, new { org_id = scopes.Require().OrgId, limit }, cancellationToken);

    /// <inheritdoc />
    public Task<int> WriteFingerprintsAsync(
        IReadOnlyList<(Guid IncidentId, IncidentFingerprint Fingerprint)> fingerprints,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fingerprints);
        // One jsonb document, since the tenant data path binds no array parameters.
        var rows = JsonSerializer.Serialize(fingerprints.Select(row =>
            new { id = row.IncidentId, fingerprint = row.Fingerprint.Value, version = row.Fingerprint.Version }));
        return db.ExecuteAsync(
            UpdateFingerprints, new { org_id = scopes.Require().OrgId, rows }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IncidentContextTarget?> LockAsync(
        Guid projectId, Guid runId, Guid incidentId, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<IncidentContextTarget>(
            Lock,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                run_id = runId,
                incident_id = incidentId,
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<int> WriteAsync(Guid incidentId, IncidentContextWrite write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        return db.ExecuteAsync(
            Update,
            new
            {
                org_id = scopes.Require().OrgId,
                incident_id = incidentId,
                error_text = write.ErrorText,
                error_text_truncated = write.ErrorTextTruncated,
                error_class = write.ErrorClass,
                locator_strategy = write.LocatorStrategy,
                old_locator = write.OldLocator,
                old_locator_name = write.OldLocatorName,
                locator_action = write.LocatorAction,
                suite_revision_id = write.SuiteRevisionId,
                environment_revision_id = write.EnvironmentRevisionId,
                dom_artifact_id = write.DomArtifactId,
                a11y_artifact_id = write.A11yArtifactId,
                trace_artifact_id = write.TraceArtifactId,
                content_hash = write.ContentHash,
                redaction_report_hash = write.RedactionReportHash,
                context_missing = JsonSerializer.Serialize(write.ContextMissing),
                fingerprint = write.Fingerprint.Value,
                fingerprint_version = write.Fingerprint.Version,
            },
            cancellationToken);
    }
}
