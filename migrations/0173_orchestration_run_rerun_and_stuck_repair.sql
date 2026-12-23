-- 0173_orchestration_run_rerun_and_stuck_repair.sql
--
-- WHY: a rerun is a new run that names its parent and what it selected, and a subset must never be re-cut when the
-- parent gains a later evidence revision, so the revision it was selected from is stored with it. The `failed_subset`
-- label then has to reach the decision: the evaluator gains the reason `subset_rerun`. Separately, a run past its
-- collection deadline that nothing moves gets one more reconcile and then one alertable record; both need a durable
-- guard so two Workers or two ticks cannot repeat them.
--
-- WHAT: `run.source_evidence_revision_id` with its tenant foreign key; a guard that keeps the three rerun columns as
-- inserted for every role; the two indexes the rerun reads use; the `evaluation` reason vocabulary widened; the
-- `run_repair` marker table; and the definer scan the Worker's scheduler role calls.
--
-- LOCKS: ACCESS EXCLUSIVE on `public.run` for the column and the trigger, a scan of `run` per index and of
-- `evaluation` for the check, all held to the end of the file; `lock_timeout` 5 s fails the file instead of queuing.
-- Forward-only and re-runnable.

set local lock_timeout = '5s';

alter table public.run
  add column if not exists source_evidence_revision_id uuid,
  drop constraint if exists run_source_evidence_revision_fk,
  add constraint run_source_evidence_revision_fk foreign key (org_id, source_evidence_revision_id)
    references public.evidence_revision (org_id, id);

create index if not exists run_parent_idx
  on public.run (org_id, parent_run_id)
  where parent_run_id is not null;

create index if not exists run_rerun_scope_idx
  on public.run (org_id, project_id, rerun_scope, created_at desc, id desc)
  where rerun_scope is not null;

-- The app role holds no UPDATE on these columns already; the trigger is what holds for every other writer, because
-- a relabelled subset run would read as a full regression.
create or replace function evidgate.run_rerun_link_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if (new.parent_run_id, new.rerun_scope, new.source_evidence_revision_id)
       is distinct from (old.parent_run_id, old.rerun_scope, old.source_evidence_revision_id) then
      raise exception 'run_rerun_link_immutable: parent_run_id, rerun_scope and source_evidence_revision_id never change'
        using errcode = '23514';
    end if;

    return new;
  end;
  $$;

revoke all on function evidgate.run_rerun_link_guard() from public;
alter function evidgate.run_rerun_link_guard() owner to evidgate_owner;

drop trigger if exists run_rerun_link_guard on public.run;
create trigger run_rerun_link_guard
  before update of parent_run_id, rerun_scope, source_evidence_revision_id on public.run
  for each row execute function evidgate.run_rerun_link_guard();

alter table public.evaluation
  drop constraint if exists evaluation_reasons_check,
  add constraint evaluation_reasons_check check (
    case
      when array_ndims(reasons) is null or array_ndims(reasons) = 1 then
        reasons <@ array['scope_build_policy_pinned', 'required_assertion_failed', 'missing_shard',
                        'count_mismatch', 'artifact_missing', 'build_mismatch', 'unknown_status',
                        'setup_error', 'stale_epoch_only', 'missing_result', 'expected_count_zero',
                        'empty_suite_allowed', 'critical_not_executed', 'unknown_required_artifact_kind',
                        'flaky_budget_exceeded', 'advisory_only_run', 'quarantined_case_failed',
                        'waiver_approved', 'flaky_critical_retry_pass', 'flaky_within_budget',
                        'subset_rerun']::text[]
        and array_position(reasons, null) is null
      else false
    end);

-- One row per run and repair step; the unique key is what makes a retry and an alert happen once.
create table if not exists public.run_repair (
  id uuid not null,
  org_id uuid not null,
  run_id uuid not null,
  action text not null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint run_repair_pkey primary key (id),
  constraint run_repair_org_id_key unique (org_id, id),
  constraint run_repair_run_action_key unique (org_id, run_id, action),
  constraint run_repair_run_fk foreign key (org_id, run_id) references public.run (org_id, id),
  constraint run_repair_action_check check (action in ('reconcile_retry', 'stuck_alert'))
);

drop trigger if exists run_repair_set_updated_at_and_version on public.run_repair;
create trigger run_repair_set_updated_at_and_version
  before update on public.run_repair
  for each row execute function public.set_updated_at_and_version();

alter table public.run_repair enable row level security;
alter table public.run_repair force row level security;

drop policy if exists run_repair_app_tenant on public.run_repair;
create policy run_repair_app_tenant on public.run_repair
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

-- The definer scan below reads across tenants as the owner.
drop policy if exists run_repair_owner_backfill on public.run_repair;
create policy run_repair_owner_backfill on public.run_repair
  for all to evidgate_owner using (true) with check (true);

revoke insert, update, delete, truncate on public.run_repair from evidgate_app;
grant select on public.run_repair to evidgate_app;
grant insert (id, org_id, run_id, action) on public.run_repair to evidgate_app;
grant select on public.run_repair to evidgate_operator;
revoke all on public.run_repair from evidgate_worker_sched;

-- A run is due when both its deadline and its last state change are older than the interval. It is offered for one
-- reconcile retry, and for one alert once that retry is itself older than the interval. A terminal run is never due.
create or replace function evidgate.stuck_runs(p_interval interval, p_limit integer)
  returns table (org_id uuid, run_id uuid, action text)
  language sql
  stable
  security definer
  set search_path = ''
  as $$
    select r.org_id, r.id,
           case when retry.run_id is null then 'reconcile_retry' else 'stuck_alert' end
      from public.run r
      left join public.run_repair retry
        on retry.org_id = r.org_id and retry.run_id = r.id and retry.action = 'reconcile_retry'
     where r.state in ('queued', 'running', 'collecting')
       and r.collection_deadline_at < now() - p_interval
       and not exists (select 1 from public.run_state_event e
                        where e.org_id = r.org_id and e.run_id = r.id and e.occurred_at >= now() - p_interval)
       and (retry.run_id is null
            or (retry.created_at < now() - p_interval
                and not exists (select 1 from public.run_repair alert
                                 where alert.org_id = r.org_id and alert.run_id = r.id
                                   and alert.action = 'stuck_alert')))
     order by r.collection_deadline_at, r.org_id, r.id
     limit least(greatest(coalesce(p_limit, 200), 1), 200)
  $$;

revoke all on function evidgate.stuck_runs(interval, integer) from public;
grant execute on function evidgate.stuck_runs(interval, integer) to evidgate_worker_sched;
