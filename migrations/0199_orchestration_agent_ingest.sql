-- 0199_orchestration_agent_ingest.sql
-- Why: agents now send events and artifacts for the jobs they lease, and a job whose agent stopped answering must
--   be freed on a clock. A second holder of a job numbers its events from where it likes, and the first holder's
--   stored sequences must not refuse them.
-- What: the sequence key of public.event becomes unique per lease epoch for rows that name a job (rows without a job
--   keep today's key); event.job_id and case_attempt.job_id reference public.job; two partial indexes and one
--   definer that names the organizations with lease work for the sweep.
-- Guards: the two foreign keys are added NOT VALID, so new rows are checked and old rows are not read. The runbook
--   docs/runbooks/stuck-run.md names the query for old rows; validate only after it answers none.
-- Lock: ACCESS EXCLUSIVE on public.event while the sequence key is rebuilt (writes and reads of events wait);
--   SHARE ROW EXCLUSIVE on event, case_attempt and job for the keys; lock_timeout 5 s stops a deploy that queues
--   behind a writer.
-- Cost: the new key is one index build that reads and sorts every row of public.event while that lock is held, so
--   its time grows with the table. On a large table stop ingestion first. Rows without a job keep the same
--   uniqueness as before (the last index column is 0 for them).
-- Rollback: stop the sweep and roll the API back, then drop evidgate.orgs_with_job_lease_work, the two indexes and
--   the two foreign keys, and restore event_run_producer_sequence_key as a unique constraint on
--   (org_id, run_id, producer_id, sequence). Restoring it fails while two epochs of a job hold the same sequence.
set local lock_timeout = '5s';

alter table public.event drop constraint if exists event_run_producer_sequence_key;
drop index if exists public.event_run_producer_sequence_key;
create unique index event_run_producer_sequence_key on public.event
  (org_id, run_id, producer_id, sequence, (coalesce(case when job_id is not null then epoch end, 0)));

alter table public.event drop constraint if exists event_job_fk;
alter table public.event
  add constraint event_job_fk foreign key (org_id, job_id) references public.job (org_id, id) not valid;

alter table public.case_attempt drop constraint if exists case_attempt_job_fk;
alter table public.case_attempt
  add constraint case_attempt_job_fk foreign key (org_id, job_id) references public.job (org_id, id) not valid;

-- The sweep's two candidate sets: leases past their end, and jobs still open.
create index if not exists job_lease_expiry_idx on public.job_lease (org_id, expires_at) where outcome = 'active';
create index if not exists job_open_idx on public.job (org_id, run_id) where state in ('queued', 'leased', 'running');

-- The sweep's one read across tenants: it answers organization ids only.
create or replace function evidgate.orgs_with_job_lease_work(p_limit integer)
  returns table (org_id uuid)
  language sql
  stable
  security definer
  set search_path = ''
  as $$
    select w.org_id
      from (
        select l.org_id
          from public.job_lease l
         where l.outcome = 'active'
           and l.expires_at <= now()
        union
        select j.org_id
          from public.job j
          join public.run r on r.org_id = j.org_id and r.id = j.run_id
         where j.state in ('queued', 'leased', 'running')
           and r.state in ('complete', 'incomplete')
      ) w
     order by w.org_id
     limit least(greatest(coalesce(p_limit, 500), 1), 5000)
  $$;

-- lint: audit-deferred platform-retention evidgate.orgs_with_job_lease_work
-- The probe changes nothing.
revoke all on function evidgate.orgs_with_job_lease_work(integer) from public;
grant execute on function evidgate.orgs_with_job_lease_work(integer) to evidgate_worker_sched;
