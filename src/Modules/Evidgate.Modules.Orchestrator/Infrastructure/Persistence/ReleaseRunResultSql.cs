using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>The read of <c>IReleaseRunResultReader</c>.</summary>
internal static class ReleaseRunResultSql
{
    /// <summary>
    /// The planned executions of the asked runs, each with the latest attempt its evidence revision admits: the same
    /// admission rule the evaluator reads by (<see cref="FrozenAttemptMembership"/>), so a later attempt never
    /// changes what an older decision is shown with. Organization and project are predicates, so a run of another
    /// project matches nothing.
    /// </summary>
    internal const string Executions = $$"""
        with wanted as (
          select w.run_id, w.revision_no
            from jsonb_to_recordset(@runs::jsonb) as w(run_id uuid, revision_no int)
        ),
        revisions as (
          select er.org_id, er.run_id, er.created_at, er.attempt_watermark
            from wanted w
            join public.run r on r.org_id = @org_id and r.project_id = @project_id and r.id = w.run_id
            join public.evidence_revision er
              on er.org_id = r.org_id and er.run_id = r.id and er.revision_no = w.revision_no
        )
        select p.run_id as "RunId",
               p.case_revision_id as "CaseRevisionId",
               p.execution_key as "ExecutionKey",
               latest.normalized_status as "Status",
               coalesce(latest.normalized_status = 'passed' and latest.had_failure, false) as "Flaky"
          from revisions er
          join public.planned_execution p on p.org_id = er.org_id and p.run_id = er.run_id
          left join lateral (
                select a.normalized_status,
                       bool_or(a.normalized_status in ('failed', 'timed_out', 'error')) over () as had_failure
                  from public.case_attempt a
                 where a.org_id = p.org_id and a.run_id = p.run_id and a.execution_key = p.execution_key
                   and {{FrozenAttemptMembership.Sql}}
                 order by a.attempt_no desc
                 limit 1) latest on true
         order by p.run_id, p.execution_key
         limit @max_rows
        """;
}
