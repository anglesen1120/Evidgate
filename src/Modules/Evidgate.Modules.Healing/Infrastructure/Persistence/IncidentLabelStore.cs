using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Application;

namespace Evidgate.Modules.Healing.Infrastructure.Persistence;

/// <summary><see cref="IIncidentLabelStore"/> over the worker's tenant transaction.</summary>
internal sealed class IncidentLabelStore(ITenantDb db, ITenantScopeAccessor scopes, IOutboxWriter outbox)
    : IIncidentLabelStore
{
    // The tenant scope's org and the payload's project and run are the scope check; RLS hides other orgs. No key update
    // lets a concurrent label insert (which holds only the foreign key's key-share lock) finish, so its unique index
    // answers the race instead of a deadlock or a serialization failure.
    private const string Lock = """
        select id as "Id",
               error_class as "ErrorClass",
               locator_action as "LocatorAction",
               content_hash as "ContentHash",
               state as "State",
               attempt_id as "AttemptId",
               trace_artifact_id as "TraceArtifactId",
               dom_artifact_id as "DomArtifactId",
               a11y_artifact_id as "A11yArtifactId"
          from public.incident
         where org_id = @org_id
           and project_id = @project_id
           and run_id = @run_id
           and id = @incident_id
           for no key update
        """;

    private const string CurrentSource = """
        select label_source
          from public.incident_label
         where org_id = @org_id
           and incident_id = @incident_id
           and superseded_by is null
        """;

    // The partial unique index incident_label_current is the arbiter: a second current row is skipped, not refused,
    // so two sessions racing for the first label both finish and exactly one leaves a row.
    private const string Insert = """
        insert into public.incident_label
          (id, org_id, incident_id, label, label_source, rule_id, rule_version, evidence_refs, reason, created_by)
        values
          (@id, @org_id, @incident_id, @label, @label_source, @rule_id::text, @rule_version::text,
           @evidence_refs::jsonb, @reason::text, @created_by::uuid)
        on conflict (org_id, incident_id) where superseded_by is null do nothing
        """;

    // Only an open incident moves; a closed or already triaged one keeps its state while the label is still stored.
    private const string MarkTriaged = """
        update public.incident
           set state = 'triaged'
         where org_id = @org_id
           and id = @incident_id
           and state = 'open'
        """;

    /// <inheritdoc />
    public Task<IncidentLabelTarget?> LockAsync(
        Guid projectId, Guid runId, Guid incidentId, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<IncidentLabelTarget>(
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
    public Task<string?> CurrentSourceAsync(Guid incidentId, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<string>(
            CurrentSource,
            new { org_id = scopes.Require().OrgId, incident_id = incidentId },
            cancellationToken);

    /// <inheritdoc />
    public async Task<int> InsertAsync(
        Guid projectId, Guid incidentId, IncidentLabelWrite write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        var labelId = Guid.CreateVersion7();
        var orgId = scopes.Require().OrgId;
        var inserted = await db.ExecuteAsync(
            Insert,
            new
            {
                id = labelId,
                org_id = orgId,
                incident_id = incidentId,
                label = write.Label,
                label_source = write.LabelSource,
                rule_id = write.RuleId,
                rule_version = write.RuleVersion,
                evidence_refs = write.EvidenceRefsJson,
                reason = write.Reason,
                created_by = write.CreatedBy,
            },
            cancellationToken).ConfigureAwait(false);
        if (inserted == 1)
        {
            // Ids only: the consumer reads the current label itself, so a later label cannot be read out of date.
            await outbox.EnqueueAsync(
                IncidentTasks.IncidentLabeled,
                IncidentTasks.ToJson(new GenerateCandidatesPayload(orgId, projectId, incidentId)),
                "incident",
                incidentId,
                $"healing:incident:{incidentId:D}:labeled:{labelId:D}",
                cancellationToken).ConfigureAwait(false);
        }

        return inserted;
    }

    /// <inheritdoc />
    public Task<int> MarkTriagedAsync(Guid incidentId, CancellationToken cancellationToken) =>
        db.ExecuteAsync(
            MarkTriaged,
            new { org_id = scopes.Require().OrgId, incident_id = incidentId },
            cancellationToken);
}
