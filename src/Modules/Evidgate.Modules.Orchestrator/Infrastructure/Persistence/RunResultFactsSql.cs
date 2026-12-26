using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>The reads of <c>IRunResultFactsReader</c>; organization and project are predicates of every one.</summary>
internal static class RunResultFactsSql
{
    internal const string Revision = """
        select r.id as "RunId",
               er.revision_no as "RevisionNo",
               er.completeness as "Completeness",
               er.missing as "Missing"
          from public.run r
          left join lateral (
                select e.revision_no, e.completeness, e.missing
                  from public.evidence_revision e
                 where e.org_id = r.org_id and e.run_id = r.id
                   and (@revision_no::int is null or e.revision_no = @revision_no::int)
                 order by e.revision_no desc
                 limit 1) er on true
         where r.org_id = @org_id and r.project_id = @project_id and r.id = @run_id
        """;

    internal const string Revisions = """
        select er.run_id as "RunId",
               er.revision_no as "RevisionNo",
               er.completeness as "Completeness",
               er.missing as "Missing"
          from jsonb_to_recordset(@runs::jsonb) as w(run_id uuid, revision_no int)
          join public.run r on r.org_id = @org_id and r.project_id = @project_id and r.id = w.run_id
          join public.evidence_revision er
            on er.org_id = r.org_id and er.run_id = r.id and er.revision_no = w.revision_no
         order by er.run_id, er.revision_no
        """;

    // The same admission rule the evaluator reads by, so a later attempt or report never changes what a stored
    // decision is summarised with. Execution keys travel as one jsonb text parameter.
    internal const string AttemptFacts = $$"""
        with keys as (
          select value as execution_key from jsonb_array_elements_text(@execution_keys::jsonb)
        ),
        er as (
          select e.org_id, e.run_id, e.created_at, e.attempt_watermark
            from public.evidence_revision e
            join public.run r on r.org_id = e.org_id and r.id = e.run_id
           where e.org_id = @org_id and r.project_id = @project_id
             and e.run_id = @run_id and e.revision_no = @revision_no
        )
        select k.execution_key as "ExecutionKey",
               (select count(*)::int
                  from public.case_attempt a
                 where a.org_id = er.org_id and a.run_id = er.run_id and a.execution_key = k.execution_key
                   and {{FrozenAttemptMembership.Sql}}) as "Attempts",
               (select {{EventExtSql.Members}} ->> 'error_summary'
                  from public.event e
                  join public.case_attempt a
                    on a.org_id = e.org_id and a.run_id = e.run_id
                   and a.execution_key = e.execution_key and a.attempt_no = e.attempt_no
                 where e.org_id = er.org_id and e.run_id = er.run_id and e.execution_key = k.execution_key
                   and e.type = 'test.finished' and not e.stale and e.received_at <= er.created_at
                   and {{EventExtSql.Members}} ->> 'error_summary' is not null
                   and {{FrozenAttemptMembership.Sql}}
                 order by e.attempt_no desc, e.received_at desc, e.sequence desc
                 limit 1) as "ErrorSummary"
          from keys k
          cross join er
         order by k.execution_key
        """;
}
