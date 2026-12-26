using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Domain;

namespace Evidgate.Modules.Healing.Infrastructure.Persistence;

/// <summary><see cref="IIncidentSettleStore"/> over the caller's tenant transaction.</summary>
internal sealed class IncidentSettleStore(ITenantDb db, ITenantScopeAccessor scopes) : IIncidentSettleStore
{
    private const string Columns = """
        id as "Id",
               run_id as "RunId",
               attempt_id as "AttemptId",
               execution_key as "ExecutionKey",
               content_hash as "ContentHash",
               trace_artifact_id as "TraceArtifactId",
               dom_artifact_id as "DomArtifactId",
               a11y_artifact_id as "A11yArtifactId",
               context_missing::text as "ContextMissing"
        """;

    private const string PendingRuns = """
        select distinct run_id as "RunId", project_id as "ProjectId"
          from public.incident
         where org_id = @org_id
           and context_state = 'pending'
           and run_id > @after
         order by run_id
         limit @limit
        """;

    // The hour covers a capture that is still queued behind a late window of zero; the clock is the database's.
    private const string Lock = $"""
        select {Columns}
          from public.incident
         where org_id = @org_id
           and project_id = @project_id
           and run_id = @run_id
           and context_state = 'pending'
           and (content_hash is not null or created_at <= now() - interval '1 hour')
           and (not @refused_run_only or created_at <= now() - interval '24 hours')
         order by id
         limit @limit
           for update skip locked
        """;

    private const string Settle = """
        with settled as (
        update public.incident i
           set context_state = s.state,
               context_settled_at = now(),
               trace_artifact_id = coalesce(s.trace_artifact_id, i.trace_artifact_id),
               dom_artifact_id = coalesce(s.dom_artifact_id, i.dom_artifact_id),
               a11y_artifact_id = coalesce(s.a11y_artifact_id, i.a11y_artifact_id),
               context_missing = s.context_missing
          from jsonb_to_recordset(@rows::jsonb) as s(
                   incident_id uuid, state text, trace_artifact_id uuid, dom_artifact_id uuid,
                   a11y_artifact_id uuid, context_missing jsonb)
         where i.org_id = @org_id
           and i.id = s.incident_id
           and i.context_state = 'pending'
        returning i.id)
        select s.id as "Id",
               exists (select 1 from public.incident_label l
                        where l.org_id = @org_id and l.incident_id = s.id
                          and l.superseded_by is null and l.label = 'test_drift') as "TestDrift"
          from settled s
        """;

    private const string Read = $"""
        select {Columns}
          from public.incident
         where org_id = @org_id
           and project_id = @project_id
           and id = @incident_id
        """;

    /// <inheritdoc />
    public Task<IReadOnlyList<PendingIncidentRun>> ListPendingRunsAsync(
        Guid after, int limit, CancellationToken cancellationToken) =>
        db.QueryAsync<PendingIncidentRun>(
            PendingRuns, new { org_id = scopes.Require().OrgId, after, limit }, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<IncidentContextRow>> LockPendingAsync(
        Guid projectId, Guid runId, int limit, bool refusedRunOnly, CancellationToken cancellationToken) =>
        db.QueryAsync<IncidentContextRow>(
            Lock,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                run_id = runId,
                limit,
                refused_run_only = refusedRunOnly,
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<SettledIncident>> SettleAsync(
        IReadOnlyList<IncidentSettlementWrite> writes, CancellationToken cancellationToken) =>
        db.QueryAsync<SettledIncident>(
            Settle,
            new
            {
                org_id = scopes.Require().OrgId,
                rows = JsonSerializer.Serialize(writes.Select(write => new
                {
                    incident_id = write.IncidentId,
                    state = IncidentStateText.ToText(write.Settlement?.State ?? IncidentContextState.Partial),
                    trace_artifact_id = write.Settlement?.Files.Trace,
                    dom_artifact_id = write.Settlement?.Files.Dom,
                    a11y_artifact_id = write.Settlement?.Files.A11y,
                    context_missing = write.Settlement?.Missing,
                })),
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<IncidentContextRow?> ReadAsync(Guid projectId, Guid incidentId, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<IncidentContextRow>(
            Read,
            new { org_id = scopes.Require().OrgId, project_id = projectId, incident_id = incidentId },
            cancellationToken);
}
