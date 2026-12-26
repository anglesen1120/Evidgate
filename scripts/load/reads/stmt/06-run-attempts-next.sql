-- source: src/Modules/Evidgate.Modules.Orchestrator/Application/Queries/ListRunAttempts.cs:257-272
-- fragment: Columns=src/Modules/Evidgate.Modules.Orchestrator/Application/Queries/ListRunAttempts.cs:198-209
-- fragment: ReadyArtifacts=src/Modules/Evidgate.Modules.Orchestrator/Application/Queries/ListRunAttempts.cs:220-234
-- params: run_id:uuid cursor_execution_key:text cursor_attempt_no:integer limit:integer
with page as (
    select a.*
      from public.case_attempt a
     where a.run_id = @run_id
       and (a.execution_key, a.attempt_no) > (@cursor_execution_key::text, @cursor_attempt_no::int)
     order by a.execution_key,
              a.attempt_no
     limit @limit
)
select a.id as attempt_id,
       a.execution_key,
       a.case_id,
       a.attempt_no,
       a.raw_status,
       a.normalized_status,
       a.started_at,
       a.finished_at,
       a.duration_ms,
       coalesce(art.artifact_count, 0) as artifact_count
  from page a
  left join (
    select ar.execution_key,
           ar.attempt_no,
           count(*)::int as artifact_count
      from public.artifact ar
     where ar.run_id = @run_id
       and ar.state = 'ready'
       and (ar.execution_key, ar.attempt_no) in (select p.execution_key, p.attempt_no from page p)
     group by ar.execution_key,
              ar.attempt_no
) art
       on art.execution_key = a.execution_key
      and art.attempt_no = a.attempt_no
 order by a.execution_key,
          a.attempt_no
