using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>The statement behind <see cref="IEvidenceFreshnessReader"/>; read-only and parameterised.</summary>
internal static class EvidenceFreshnessSql
{
    /// <summary>
    /// One row per use, whatever the count: the uses travel as one <c>jsonb</c> parameter and every lookup is an index
    /// probe. The late-window end repeats the two instants <see cref="RunAdmissionPolicy.LateWindowOpenSql"/> tests, so
    /// it is served only while that predicate holds.
    /// </summary>
    internal const string Facts = $"""
        select u.run_id as "RunId",
               u.component_key as "ComponentKey",
               r.state = 'canceled' as "RunCanceled",
               n.revision_no as "NewestRevision",
               used.created_at as "EvidenceAt",
               first.created_at as "RunEndedAt",
               c.created_at as "DigestRecordedAt",
               case when {RunAdmissionPolicy.LateWindowOpenSql}
                    then case r.state when 'incomplete' then r.collection_deadline_at else r.completed_at end
                         + make_interval(mins => r.late_window_minutes)
               end as "LateUntil"
          from jsonb_to_recordset(@uses::jsonb) as u(run_id uuid, component_key text, evidence_revision integer)
          join public.run r
            on r.org_id = @org_id and r.id = u.run_id
          left join lateral (
              select er.revision_no
                from public.evidence_revision er
               where er.org_id = @org_id and er.run_id = u.run_id
               order by er.revision_no desc
               limit 1
          ) n on true
          left join public.evidence_revision used
            on used.org_id = @org_id and used.run_id = u.run_id and used.revision_no = u.evidence_revision
          left join public.evidence_revision first
            on first.org_id = @org_id and first.run_id = u.run_id and first.revision_no = 1
          left join public.release_component c
            on c.org_id = @org_id and c.release_id = @release_id::uuid and c.component_key = u.component_key
        """;
}
