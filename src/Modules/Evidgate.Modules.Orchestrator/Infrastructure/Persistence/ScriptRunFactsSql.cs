using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>
/// The read of <c>IScriptRunFactsReader</c>: one statement for every asked run. A run's verdict counts come from the
/// attempts admitted to its newest evidence revision (<see cref="FrozenAttemptMembership"/>, the
/// evaluator's admission rule), so a later attempt never changes them while a newer revision does. Organisation and
/// project are predicates, so a run of another project matches nothing.
/// </summary>
internal static class ScriptRunFactsSql
{
    internal const string Facts = $$"""
        with wanted as (
          select w.run_id
            from jsonb_to_recordset(@run_ids::jsonb) as w(run_id uuid)
        ),
        runs as (
          select r.id, r.state, r.updated_at, r.origin, r.environment_revision_id, r.is_fork,
                 (r.rerun_scope is not distinct from 'failed_subset') as partial_rerun,
                 coalesce(r.test_commit, r.head_sha) as test_commit,
                 -- Numbers are written out in full here; past the cap the build is not identified.
                 case when octet_length(r.components::text) > 65536 then '{}' else r.components::text end as components
            from wanted w
            join public.run r
              on r.org_id = @org_id and r.project_id = @project_id and r.id = w.run_id
        ),
        newest as (
          select distinct on (er.run_id) er.run_id, er.id, er.revision_no
            from public.evidence_revision er
            join runs r on r.id = er.run_id and er.org_id = @org_id
           order by er.run_id, er.revision_no desc
        ),
        first_rev as (
          select er.run_id, er.created_at
            from public.evidence_revision er
            join runs r on r.id = er.run_id and er.org_id = @org_id
           where er.revision_no = 1
        ),
        finished as (
          select r.*,
                 (r.state = 'canceled') as canceled,
                 case
                   when r.state = 'canceled' then r.updated_at
                   when r.state in ('complete', 'incomplete') then fr.created_at
                 end as finished_at,
                 case when r.state in ('complete', 'incomplete') then n.id end as revision_id,
                 case when r.state in ('complete', 'incomplete') then coalesce(n.revision_no, 0) else 0 end as revision_no
            from runs r
            left join newest n on n.run_id = r.id
            left join first_rev fr on fr.run_id = r.id
        ),
        execs as (
          select f.id as run_id,
                 count(*) filter (where pe.required) as required,
                 count(distinct pe.case_revision_id) filter (where pe.required) as case_revisions,
                 (array_agg(pe.case_revision_id order by pe.case_revision_id) filter (where pe.required))[1] as case_revision_id,
                 count(*) filter (where pe.required and latest.normalized_status = 'passed' and latest.attempt_no = 1) as passed_first,
                 count(*) filter (where pe.required and latest.normalized_status = 'passed' and latest.attempt_no > 1) as passed_later,
                 max(latest.attempt_no) filter (where pe.required) as attempt_no
            from finished f
            join public.planned_execution pe on pe.org_id = @org_id and pe.run_id = f.id
            join public.test_revision tr on tr.org_id = @org_id and tr.id = pe.case_revision_id and tr.case_id = @test_case_id
            left join lateral (
                  select a.normalized_status, a.attempt_no
                    from public.case_attempt a
                    join public.evidence_revision er
                      on er.org_id = a.org_id and er.run_id = a.run_id and er.id = f.revision_id
                   where a.org_id = @org_id and a.run_id = f.id and a.execution_key = pe.execution_key
                     and {{FrozenAttemptMembership.Sql}}
                   order by a.attempt_no desc
                   limit 1) latest on true
           where @test_case_id is not null
           group by f.id
        )
        select f.id as "RunId",
               f.canceled as "Canceled",
               f.revision_id as "RevisionId",
               f.revision_no as "RevisionNo",
               f.finished_at as "FinishedAt",
               f.origin as "Origin",
               f.test_commit as "TestCommit",
               f.environment_revision_id as "EnvironmentRevisionId",
               f.components as "ComponentsJson",
               e.case_revision_id as "CaseRevisionId",
               coalesce(e.case_revisions, 0) as "CaseRevisions",
               coalesce(e.required, 0) as "Required",
               coalesce(e.passed_first, 0) as "PassedFirst",
               coalesce(e.passed_later, 0) as "PassedLater",
               e.attempt_no as "AttemptNo",
               f.is_fork as "IsFork",
               f.partial_rerun as "PartialRerun"
          from finished f
          left join execs e on e.run_id = f.id
        """;
}
