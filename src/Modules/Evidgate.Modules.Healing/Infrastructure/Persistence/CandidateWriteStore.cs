using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Application;

namespace Evidgate.Modules.Healing.Infrastructure.Persistence;

/// <summary><see cref="ICandidateWriteStore"/> over the worker's tenant transaction.</summary>
internal sealed class CandidateWriteStore(ITenantDb db, ITenantScopeAccessor scopes) : ICandidateWriteStore
{
    private const string ReadIncident = """
        select i.run_id as "RunId",
               i.case_id as "CaseId",
               i.locator_strategy as "LocatorStrategy",
               i.old_locator as "OldLocator",
               i.old_locator_name as "OldLocatorName",
               i.locator_action as "LocatorAction",
               i.content_hash as "ContentHash",
               i.context_captured_at as "ContextCapturedAt",
               l.label as "Label",
               l.created_at as "LabelCreatedAt"
          from public.incident i
          left join public.incident_label l
            on l.org_id = i.org_id
           and l.incident_id = i.id
           and l.superseded_by is null
         where i.org_id = @org_id
           and i.project_id = @project_id
           and i.id = @incident_id
        """;

    // `for no key update` conflicts with itself and with a label writer's lock, not with the candidate's foreign key.
    private const string LockIncident = """
        select id
          from public.incident
         where org_id = @org_id
           and project_id = @project_id
           and id = @incident_id
           for no key update
        """;

    private const string Ledger = """
        select candidate_hash as "CandidateHash",
               state in ('proposed', 'validated') as "Live"
          from public.healing_candidate
         where org_id = @org_id
           and incident_id = @incident_id
        """;

    private const string Insert = """
        insert into public.healing_candidate
          (id, org_id, project_id, incident_id, strategy, candidate_hash, base_script_revision, base_content_hash,
           context_hash, rule_version, step_no, old_locator, new_locator, patch_artifact_id, uniqueness, confidence,
           retrieval_refs, expires_at)
        values
          (@id, @org_id, @project_id, @incident_id, @strategy, @candidate_hash, @base_script_revision,
           @base_content_hash, @context_hash, @rule_version, @step_no, @old_locator::jsonb, @new_locator::jsonb,
           @patch_artifact_id, @uniqueness, @confidence, @retrieval_refs::jsonb, @expires_at)
        """;

    /// <inheritdoc />
    public Task<CandidateIncident?> ReadIncidentAsync(
        Guid projectId, Guid incidentId, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<CandidateIncident>(
            ReadIncident,
            new { org_id = scopes.Require().OrgId, project_id = projectId, incident_id = incidentId },
            cancellationToken);

    /// <inheritdoc />
    public async Task<bool> LockIncidentAsync(
        Guid projectId, Guid incidentId, CancellationToken cancellationToken) =>
        await db.QuerySingleOrDefaultAsync<Guid?>(
            LockIncident,
            new { org_id = scopes.Require().OrgId, project_id = projectId, incident_id = incidentId },
            cancellationToken).ConfigureAwait(false) is not null;

    /// <inheritdoc />
    public Task<IReadOnlyList<CandidateLedgerRow>> LedgerAsync(Guid incidentId, CancellationToken cancellationToken) =>
        db.QueryAsync<CandidateLedgerRow>(
            Ledger,
            new { org_id = scopes.Require().OrgId, incident_id = incidentId },
            cancellationToken);

    /// <inheritdoc />
    public Task InsertAsync(CandidateWrite write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        return db.ExecuteAsync(
            Insert,
            new
            {
                id = write.Id,
                org_id = scopes.Require().OrgId,
                project_id = write.ProjectId,
                incident_id = write.IncidentId,
                strategy = write.Strategy,
                candidate_hash = write.CandidateHash,
                base_script_revision = write.BaseScriptRevision,
                base_content_hash = write.BaseContentHash,
                context_hash = write.ContextHash,
                rule_version = write.RuleVersion,
                step_no = write.StepNo,
                old_locator = write.OldLocatorJson,
                new_locator = write.NewLocatorJson,
                patch_artifact_id = write.PatchArtifactId,
                uniqueness = write.Uniqueness,
                confidence = write.Confidence,
                retrieval_refs = write.RetrievalRefsJson,
                expires_at = write.ExpiresAt,
            },
            cancellationToken);
    }
}
